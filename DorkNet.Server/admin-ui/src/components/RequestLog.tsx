import { useState } from 'react';
import { absoluteTime, clock } from '../lib/format';
import { requestName } from '../lib/ops';
import type { PlayerLogEntry } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Empty } from './Empty';
import { LoadError, Loading } from './Panel';
import { Status } from './Status';

// The last requests one player's game made. The server keeps the newest few
// hundred per player.
export function RequestLog({ playerId }: { playerId: number }) {
  const { data, error, refresh } = useLive<PlayerLogEntry[]>(`/players/${playerId}/logs?take=500`, 5_000);
  const [filter, setFilter] = useState('');
  const [problemsOnly, setProblemsOnly] = useState(false);
  const words = filter.trim().toLowerCase();
  const rows = (data ?? []).filter(r => (!problemsOnly || r.status >= 400)
    && (!words || `${r.method} ${r.host} ${r.path} ${r.status} ${requestName(`${r.method} ${r.path}`)}`.toLowerCase().includes(words)));
  return (
    <div>
      <div className="mb-2 flex flex-wrap items-center gap-x-4 gap-y-2">
        <input type="search" value={filter} onChange={e => setFilter(e.target.value)} placeholder="Find by name, address or status" aria-label="Find a request" className="input sm:!w-72" />
        <label className="flex items-center gap-2"><input type="checkbox" checked={problemsOnly} onChange={e => setProblemsOnly(e.target.checked)} /> Only problems</label>
        <span className="text-[13px] text-ink-400 sm:ml-auto">{data ? `${rows.length} of ${data.length}. Updates by itself.` : ''}</span>
      </div>
      {error && <LoadError what="the requests" error={error} onRetry={refresh} className="mb-2" />}
      {!data && !error && <Loading what="requests" />}
      {data && rows.length === 0 && <Empty title={data.length ? 'No requests match' : 'No requests yet'} blurb={data.length ? undefined : 'They show up here once this player opens the game.'} />}
      {rows.length > 0 && (
        <div className="table-scroll -mx-4 sm:-mx-[18px]">
          <table className="data min-w-[640px]">
            <thead><tr><th>Time</th><th>Request</th><th>Answer</th><th className="num">Took</th></tr></thead>
            <tbody>
              {rows.map((r, i) => (
                <tr key={`${r.timestamp}-${i}`} className="table-row-hover">
                  <td className="whitespace-nowrap text-ink-400" title={absoluteTime(r.timestamp)}>{clock(new Date(r.timestamp))}</td>
                  <td>
                    <b className="font-semibold">{requestName(`${r.method} ${r.path}`)}</b>
                    <div className="break-all font-mono text-xs text-ink-400" title={r.host}>{r.method} {r.path}{r.query && (r.query.startsWith('?') ? r.query : `?${r.query}`)}</div>
                  </td>
                  <td><Status kind={r.status >= 500 ? 'bad' : r.status >= 400 ? 'warn' : 'ok'}>{r.status >= 500 ? 'Failed' : r.status >= 400 ? 'Refused' : 'Fine'} ({r.status})</Status></td>
                  <td className="num whitespace-nowrap">{r.elapsedMs} ms</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
