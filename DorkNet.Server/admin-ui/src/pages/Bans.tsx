import { useState } from 'react';
import { Link } from 'react-router';
import { del, post } from '../lib/api';
import { announceChange, useChanges } from '../lib/changes';
import { absoluteTime, relativeTime, shortDate } from '../lib/format';
import { nameOf, plural, type PlayerBan } from '../lib/ops';
import type { IpBan } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { Modal } from '../components/Modal';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { usePlayerActions, type Target } from '../components/PlayerActions';
import { PlayerCell } from '../components/PlayerAvatar';
import { PlayerPicker } from '../components/PlayerPicker';
import { Status } from '../components/Status';
import { useToast } from '../components/Toast';

// Bans this long are the panel's "for good".
const forGood = (until: string) => new Date(until).getTime() - Date.now() > 20 * 365 * 86_400_000;

export function Bans() {
  const act = usePlayerActions();
  const [picking, setPicking] = useState(false);
  const { data, error, refresh } = useLive<PlayerBan[]>('/bans', 30_000);
  useChanges(refresh);
  const target = (b: PlayerBan): Target => ({ id: b.id, username: b.username, name: nameOf(b), bannedUntil: b.bannedUntil });
  return (
    <div>
      <PageHeader title="Bans" note={data && `${plural(data.length, 'player')} banned now`} actions={<button type="button" className="btn-primary" onClick={() => setPicking(true)}>Ban a player…</button>} />
      <Panel flush title="Players" className="mb-3.5">
        {error && <div className="px-4 pb-4"><LoadError what="the bans" error={error} onRetry={refresh} /></div>}
        {!data && !error && <Loading what="bans" />}
        {data?.length === 0 && <Empty title="Nobody is banned" blurb="Bans show up here until they end or you lift them." />}
        {data && data.length > 0 && (
          <div className="table-scroll">
            <table className="data min-w-[820px]">
              <thead><tr><th>Player</th><th>Why</th><th>Banned by</th><th>Ends</th><th>Last address</th><th><span className="sr-only">Actions</span></th></tr></thead>
              <tbody>
                {data.map(b => (
                  <tr key={b.id} className="table-row-hover">
                    <td><Link to={`/players/${b.id}`} className="block"><PlayerCell id={b.id} username={b.username} name={nameOf(b)} image={b.profileImageName} /></Link></td>
                    <td className="max-w-[280px] break-words">{b.reason || <span className="text-ink-400">No reason given</span>}</td>
                    <td>{b.bannedBy ?? <span className="text-ink-400">Unknown</span>}{b.bannedAt && <div className="text-[13px] text-ink-400" title={absoluteTime(b.bannedAt)}>{relativeTime(b.bannedAt)}</div>}</td>
                    <td title={absoluteTime(b.bannedUntil)}>{forGood(b.bannedUntil) ? 'Never' : <>{relativeTime(b.bannedUntil)}<div className="text-[13px] text-ink-400">{shortDate(b.bannedUntil)}</div></>}</td>
                    <td className="font-mono text-xs">{b.lastIp ?? '—'}</td>
                    <td><div className="flex justify-end gap-1.5">
                      <button type="button" className="btn-secondary btn-sm" onClick={() => act('ban', [target(b)])} aria-label={`Change the ban on ${nameOf(b)}`}>Change…</button>
                      <button type="button" className="btn-secondary btn-sm" onClick={() => act('unban', [target(b)])} aria-label={`Lift the ban on ${nameOf(b)}`}>Lift…</button>
                    </div></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Panel>
      <Addresses />
      {picking && (
        <Modal title="Ban a player" open size="sm" onClose={() => setPicking(false)} footer={<button type="button" className="btn-secondary" onClick={() => setPicking(false)}>Cancel</button>}>
          <div className="min-h-[300px]">
            <span className="label mb-1 block">Who?</span>
            <PlayerPicker label="Player to ban" autoFocus onPick={p => { setPicking(false); act('ban', [{ id: p.id, username: p.username, name: p.name, online: p.online }]); }} />
          </div>
        </Modal>
      )}
    </div>
  );
}

function Addresses() {
  const toast = useToast();
  const { data, error, refresh } = useLive<IpBan[]>('/ipbans', 60_000);
  useChanges(refresh);
  const [adding, setAdding] = useState(false);
  const [lifting, setLifting] = useState<IpBan | null>(null);
  const over = (b: IpBan) => !!b.until && new Date(b.until).getTime() <= Date.now();
  return (
    <Panel flush title="Addresses" aside={<button type="button" className="btn-secondary btn-sm" onClick={() => setAdding(true)}>Ban an address…</button>}>
      {error && <div className="px-4 pb-4"><LoadError what="the banned addresses" error={error} onRetry={refresh} /></div>}
      {!data && !error && <Loading what="addresses" />}
      {data?.length === 0 && <Empty title="No banned addresses" blurb="Ban an address when someone keeps making new accounts. Everyone at that address is kept out." />}
      {data && data.length > 0 && (
        <div className="table-scroll">
          <table className="data min-w-[640px]">
            <thead><tr><th>Address</th><th>Why</th><th>Since</th><th>Ends</th><th><span className="sr-only">Actions</span></th></tr></thead>
            <tbody>
              {data.map(b => (
                <tr key={b.id} className="table-row-hover">
                  <td className="font-mono text-xs">{b.cidr}</td>
                  <td className="max-w-[320px] break-words">{b.reason || <span className="text-ink-400">No reason given</span>}</td>
                  <td title={absoluteTime(b.bannedAt)}>{relativeTime(b.bannedAt)}</td>
                  <td title={b.until ? absoluteTime(b.until) : undefined}>{over(b) ? <Status kind="off">Ended</Status> : b.until ? relativeTime(b.until) : 'Never'}</td>
                  <td className="text-right"><button type="button" className="btn-secondary btn-sm" onClick={() => setLifting(b)} aria-label={`${over(b) ? 'Remove' : 'Lift the ban on'} ${b.cidr}`}>{over(b) ? 'Remove…' : 'Lift…'}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {adding && <AddressDialog onClose={() => setAdding(false)} />}
      <Confirm
        open={!!lifting}
        onClose={() => setLifting(null)}
        title="Lift the ban on this address"
        body={<>Players at <b className="font-mono">{lifting?.cidr}</b> can connect again. Accounts that are banned themselves stay banned.</>}
        confirmLabel="Lift ban"
        onConfirm={async () => {
          try { await del(`/ipbans/${lifting!.id}`); toast.push(`${lifting!.cidr} can connect again.`, 'success'); }
          catch (e) { toast.push(`The ban on ${lifting!.cidr} is still there: ${(e as Error).message}`, 'error'); }
          announceChange();
        }}
      />
    </Panel>
  );
}

function AddressDialog({ onClose }: { onClose: () => void }) {
  const toast = useToast();
  const [cidr, setCidr] = useState('');
  const [reason, setReason] = useState('');
  const [days, setDays] = useState('7');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const address = cidr.trim();
  // IPv4 or IPv6, alone or as a range. The server compares them literally.
  const looksRight = /^(\d{1,3}(\.\d{1,3}){3}(\/([0-9]|[12]\d|3[0-2]))?|[0-9a-fA-F:]*:[0-9a-fA-F:.]*(\/\d{1,3})?)$/.test(address);
  const add = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!looksRight) return;
    setBusy(true);
    setError(null);
    try {
      await post('/ipbans', { Cidr: address, Reason: reason.trim(), DurationDays: days ? Number(days) : null });
      toast.push(`${address} can't connect any more.`, 'success');
      announceChange();
      onClose();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal title="Ban an address" open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="ban-address" className="btn-danger" disabled={busy || !looksRight}>{busy ? 'Banning…' : 'Ban address'}</button>
    </>}>
      <form id="ban-address" onSubmit={add} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <label className="block">
          <span className="label mb-1 block">Address or range</span>
          <input value={cidr} onChange={e => setCidr(e.target.value)} className="input font-mono text-xs" placeholder="203.0.113.7 or 203.0.113.0/24" autoComplete="off" spellCheck={false} data-autofocus />
          <span className="mt-1.5 block text-[13px] text-ink-400">{address && !looksRight ? "That isn't an address yet." : "Everyone at it is kept out, also people sharing a home or school. A player's last address is on their page."}</span>
        </label>
        <label className="block">
          <span className="label mb-1 block">For how long</span>
          <select value={days} onChange={e => setDays(e.target.value)} className="input">
            <option value="1">1 day</option><option value="7">7 days</option><option value="30">30 days</option><option value="365">1 year</option><option value="">Until I lift it</option>
          </select>
        </label>
        <label className="block">
          <span className="label mb-1 block">Why (for other admins)</span>
          <input value={reason} onChange={e => setReason(e.target.value)} className="input" />
        </label>
      </form>
    </Modal>
  );
}
