import { useState } from 'react';
import { Link } from 'react-router';
import { post } from '../lib/api';
import { announceChange, useChanges } from '../lib/changes';
import { absoluteTime, relativeTime, shortDate } from '../lib/format';
import { plural } from '../lib/ops';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { Plus } from '../components/Icons';
import { Modal } from '../components/Modal';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { Status, type StatusKind } from '../components/Status';
import { useToast } from '../components/Toast';

interface SignupCode {
  id: number;
  code: string;
  descriptor: string;
  createdAt: string;
  expiresAt: string | null;
  revoked: boolean;
  redeemedAt: string | null;
  redeemedByPlayerId: number | null;
  redeemedByUsername: string | null;
  status: 'active' | 'redeemed' | 'revoked' | 'expired';
}

const STATES: Record<SignupCode['status'], { kind: StatusKind; word: string }> = {
  active: { kind: 'ok', word: 'Ready to use' },
  redeemed: { kind: 'off', word: 'Used' },
  revoked: { kind: 'bad', word: 'Revoked' },
  expired: { kind: 'warn', word: 'Expired' },
};

export function SignupCodes() {
  const toast = useToast();
  const { data, error, refresh } = useLive<SignupCode[]>('/signup-codes', 30_000);
  useChanges(refresh);
  const [creating, setCreating] = useState(false);
  const [revoking, setRevoking] = useState<SignupCode | null>(null);
  const ready = data?.filter(c => c.status === 'active').length ?? 0;
  const copy = async (code: string) => {
    try { await navigator.clipboard.writeText(code); toast.push('Code copied.', 'success'); }
    catch { toast.push("The browser didn't allow copying. Select the code yourself.", 'error'); }
  };
  return (
    <div>
      <PageHeader
        title="Sign-up codes"
        note={data && `${plural(ready, 'code')} ready to use`}
        blurb="Each code makes one account, also while new accounts are turned off. Players enter it on the website, at /join."
        actions={<button type="button" className="btn-primary" onClick={() => setCreating(true)}><Plus /> New code…</button>}
      />
      {error && <LoadError what="the codes" error={error} onRetry={refresh} className="mb-3.5" />}
      <div className="card">
        {!data && !error && <Loading what="codes" />}
        {data?.length === 0 && <Empty title="No codes yet" blurb="Make one for each person you want to let in." />}
        {data && data.length > 0 && (
          <div className="table-scroll">
            <table className="data min-w-[760px]">
              <thead><tr><th>Code</th><th>For</th><th>State</th><th>Used by</th><th>Ends</th><th><span className="sr-only">Actions</span></th></tr></thead>
              <tbody>
                {data.map(c => (
                  <tr key={c.id} className="table-row-hover">
                    <td className="font-mono">{c.code}</td>
                    <td>{c.descriptor || '—'}<div className="text-[13px] text-ink-400" title={absoluteTime(c.createdAt)}>Made {shortDate(c.createdAt)}</div></td>
                    <td><Status kind={STATES[c.status].kind}>{STATES[c.status].word}</Status></td>
                    <td>{c.redeemedByPlayerId ? <><Link to={`/players/${c.redeemedByPlayerId}`} className="font-medium hover:underline">{c.redeemedByUsername ?? `#${c.redeemedByPlayerId}`}</Link><div className="text-[13px] text-ink-400" title={absoluteTime(c.redeemedAt)}>{relativeTime(c.redeemedAt)}</div></> : '—'}</td>
                    <td title={c.expiresAt ? absoluteTime(c.expiresAt) : undefined}>{c.expiresAt ? relativeTime(c.expiresAt) : 'Never'}</td>
                    <td className="num whitespace-nowrap">
                      {c.status === 'active' && <>
                        <button type="button" className="btn-secondary btn-sm" onClick={() => copy(c.code)} aria-label={`Copy ${c.code}`}>Copy</button>{' '}
                        <button type="button" className="btn-warn btn-sm" onClick={() => setRevoking(c)} aria-label={`Revoke ${c.code}`}>Revoke…</button>
                      </>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
      {creating && <NewCode onClose={() => setCreating(false)} onCopy={copy} />}
      <Confirm
        open={!!revoking}
        onClose={() => setRevoking(null)}
        title={`Revoke ${revoking?.code}`}
        body={`${revoking?.descriptor ? `The code for ${revoking.descriptor}` : 'This code'} can't be used any more.`}
        confirmLabel="Revoke code"
        destructive
        onConfirm={async () => {
          try { await post(`/signup-codes/${revoking!.id}/revoke`); toast.push('Code revoked.', 'success'); }
          catch (e) { toast.push(`The code wasn't revoked: ${(e as Error).message}`, 'error'); }
          announceChange();
        }}
      />
    </div>
  );
}

function NewCode({ onClose, onCopy }: { onClose: () => void; onCopy: (code: string) => void }) {
  const [descriptor, setDescriptor] = useState('');
  const [expiresAt, setExpiresAt] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [made, setMade] = useState<{ code: string; who: string } | null>(null);
  const create = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const who = descriptor.trim();
    try {
      const { code } = await post<{ code: string }>('/signup-codes', { Descriptor: who, ExpiresAt: expiresAt ? new Date(expiresAt).toISOString() : null });
      setMade({ code, who });
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
      announceChange();
    }
  };
  if (made) {
    return (
      <Modal title="New sign-up code" open size="sm" onClose={onClose} footer={<>
        <button type="button" className="btn-secondary" onClick={onClose}>Done</button>
        <button type="button" className="btn-primary" onClick={() => onCopy(made.code)}>Copy</button>
      </>}>
        <p className="mb-2">Send this to {made.who || 'one person'}. It works once.</p>
        <p className="select-all rounded-md bg-ink-850 px-3 py-3 text-center font-mono text-lg">{made.code}</p>
      </Modal>
    );
  }
  return (
    <Modal title="New sign-up code" open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="new-code" className="btn-primary" disabled={busy}>{busy ? 'Making…' : 'Make code'}</button>
    </>}>
      <form id="new-code" onSubmit={create} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <label className="block">
          <span className="label mb-1 block">Who is it for?</span>
          <input className="input" value={descriptor} onChange={e => setDescriptor(e.target.value)} data-autofocus />
          <span className="mt-1.5 block text-[13px] text-ink-400">Only admins see this.</span>
        </label>
        <label className="block">
          <span className="label mb-1 block">Works until (optional)</span>
          <input type="datetime-local" className="input" value={expiresAt} onChange={e => setExpiresAt(e.target.value)} />
        </label>
      </form>
    </Modal>
  );
}
