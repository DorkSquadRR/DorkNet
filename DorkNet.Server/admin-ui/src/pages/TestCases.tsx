import { useState } from 'react';
import { api } from '../lib/api';
import { useLive } from '../lib/useLive';
import { PageHeader } from '../components/PageHeader';
import { Empty } from '../components/Empty';
import { Loading, LoadError } from '../components/Panel';
import { Status, type StatusKind } from '../components/Status';
import { useToast } from '../components/Toast';

// QA test cases and the GitHub issues filed against them.
//
// Status values match the client's TestCaseStatus enum. Only Failed<->Passed
// are the reconciler's to move (a closed issue means fixed), so a Claimed case
// is never rewritten by a sync — see docs/admin.md.
const STATUS: Record<number, { label: string; kind: StatusKind }> = {
  0: { label: 'Not tested yet', kind: 'off' },
  1: { label: 'Being tested', kind: 'warn' },
  2: { label: 'Failed', kind: 'bad' },
  3: { label: 'Passed', kind: 'ok' },
};

interface TestCaseRow {
  id: string;
  key: string;
  title: string;
  roomName: string;
  status: number;
  testPassId: number | null;
  issueUrl: string;
  issueNumber: number | null;
  updatedAt: string;
}

interface TestCaseList {
  githubConfigured: boolean;
  repository: string;
  cases: TestCaseRow[];
}

export function TestCases() {
  const toast = useToast();
  const [status, setStatus] = useState<number | ''>('');
  const query = status === '' ? '' : `?status=${status}`;
  const { data, error, refresh } = useLive<TestCaseList>(`/testcases${query}`, 60_000);
  const [busy, setBusy] = useState<string | null>(null);
  const [syncing, setSyncing] = useState(false);

  const fileIssue = async (row: TestCaseRow) => {
    setBusy(row.id);
    try {
      const res = await api<{ issue: { number: number; url: string }; created: boolean }>(
        `/testcases/${row.id}/issue`, { method: 'POST' },
      );
      toast.push(
        res.created
          ? `Filed #${res.issue.number} for ${row.key}`
          : `${row.key} is already linked to #${res.issue.number}`,
        'success',
      );
      refresh();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(null);
    }
  };

  const unlink = async (row: TestCaseRow) => {
    setBusy(row.id);
    try {
      // Unlink only — the issue itself is deliberately left open.
      await api(`/testcases/${row.id}/issue`, { method: 'DELETE' });
      toast.push(`Unlinked ${row.key}`, 'success');
      refresh();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(null);
    }
  };

  const sync = async () => {
    setSyncing(true);
    try {
      const res = await api<{ reconciled: number }>('/testcases/issues/sync', { method: 'POST' });
      toast.push(
        res.reconciled === 0 ? 'Everything already in sync' : `Updated ${res.reconciled} case(s)`,
        'success',
      );
      refresh();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setSyncing(false);
    }
  };

  const off = data ? !data.githubConfigured : false;
  return (
    <div>
      <PageHeader
        title="Client tests"
        blurb="What testers check in the game, and the GitHub issues filed for what failed."
        actions={<>
          <select value={status} onChange={e => setStatus(e.target.value === '' ? '' : Number(e.target.value))} aria-label="Show tests with this result" className="input !w-auto">
            <option value="">Every result</option>
            {Object.entries(STATUS).map(([value, s]) => <option key={value} value={value}>{s.label}</option>)}
          </select>
          <button type="button" onClick={sync} className="btn-secondary" disabled={syncing || !data?.githubConfigured}>
            {syncing ? 'Checking…' : 'Update from GitHub'}
          </button>
        </>}
      />
      {/* A server with no GitHub token is an ordinary deployment, so this is a
          note rather than an error. */}
      {off && (
        <p className="card mb-3.5 px-4 py-3">
          Filing issues is off. Set <code className="font-mono text-xs">GitHub:Token</code> and <code className="font-mono text-xs">GitHub:Repository</code> on the server to turn it on.
        </p>
      )}
      {error && <LoadError what="the tests" error={error} onRetry={refresh} className="mb-3.5" />}
      <div className="card">
        {!data && !error && <Loading what="tests" />}
        {data?.cases.length === 0 && <Empty title="No tests" blurb={status === '' ? 'Tests show up here once a test build of the game sends them.' : 'None have this result.'} />}
        {data && data.cases.length > 0 && (
          <div className="table-scroll">
            <table className="data min-w-[680px]">
              <thead><tr><th>Test</th><th>Room</th><th>Result</th><th>Issue</th></tr></thead>
              <tbody>
                {data.cases.map(row => {
                  const state = STATUS[row.status] ?? STATUS[0];
                  return (
                    <tr key={row.id} className="table-row-hover">
                      <td><b className="font-semibold">{row.title}</b><div className="text-[13px] text-ink-400"><span className="font-mono text-xs">{row.key}</span>{row.testPassId !== null && `, pass ${row.testPassId}`}</div></td>
                      <td>{row.roomName || '—'}</td>
                      <td><Status kind={state.kind}>{state.label}</Status></td>
                      <td className="whitespace-nowrap">
                        {row.issueNumber !== null ? (
                          <span className="flex items-center gap-2">
                            <a href={row.issueUrl} target="_blank" rel="noreferrer" className="link">#{row.issueNumber}</a>
                            <button type="button" onClick={() => unlink(row)} disabled={busy === row.id} className="btn-secondary btn-sm" title="The issue on GitHub stays open">Unlink</button>
                          </span>
                        ) : (
                          <button type="button" onClick={() => fileIssue(row)} disabled={busy === row.id || off} className="btn-secondary btn-sm">{busy === row.id ? 'Filing…' : 'File an issue'}</button>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}
