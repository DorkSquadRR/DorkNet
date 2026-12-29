import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { absoluteTime, clock, dayOrTime, num, since } from '../lib/format';
import {
  CHECK_NAMES, CHECK_STATES, plural, problemTitle, requestName,
  type Failure, type Health as HealthData, type HealthRange, type HealthRequests, type RouteUse,
} from '../lib/ops';
import { useLive } from '../lib/useLive';
import { AnnounceDialog } from '../components/Announce';
import { Chart, type Series } from '../components/Chart';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { Segmented } from '../components/Segmented';
import { Status } from '../components/Status';
import { useToast } from '../components/Toast';

const RANGES: Array<{ key: HealthRange; label: string }> = [{ key: '1h', label: '1 hour' }, { key: '8h', label: '8 hours' }, { key: '7d', label: '7 days' }];
const SPAN: Record<HealthRange, string> = { '1h': 'the last hour', '8h': 'the last 8 hours', '7d': 'the last 7 days' };

export function Health() {
  const [range, setRange] = useState<HealthRange>('8h');
  const [maintenance, setMaintenance] = useState(false);
  const health = useLive<HealthData>('/health', 10_000);
  const requests = useLive<HealthRequests>(`/health/requests?range=${range}`, 30_000);
  const h = health.data;
  const r = requests.data;
  const failing = h?.problems.find(p => p.since);
  const mark = failing?.since ? { at: failing.since, label: 'Problem started' } : null;
  const failed = useMemo<Series[]>(() => [{ label: 'Failed requests', values: r?.failed ?? [], colour: 'main', area: true }], [r]);
  const median = useMemo<Series[]>(() => [{ label: 'Time to answer', values: r?.median ?? [], colour: 'main' }], [r]);
  const total = r?.requests.reduce((a, b) => a + b, 0) ?? 0;
  const failures = r?.failed.reduce((a, b) => a + b, 0) ?? 0;

  return (
    <div>
      <PageHeader
        title="Server health"
        note={h && `Running for ${since(h.startedAt)}, since ${absoluteTime(h.startedAt)}`}
        actions={<>
          <Segmented label="Time shown" options={RANGES} value={range} onChange={setRange} />
          <button type="button" className="btn-secondary" onClick={() => setMaintenance(true)}>Start maintenance…</button>
        </>}
      />
      {health.error && <LoadError what="the server's state" error={health.error} onRetry={health.refresh} className="mb-3.5" />}
      {h && (
        <section aria-label="Server state" className="card mb-3.5 overflow-hidden">
          {h.problems.map(p => (
            <div key={p.key} className="flex flex-wrap items-center gap-x-3.5 gap-y-1 border-b border-warn/20 bg-[rgb(var(--warn-tint))] px-4 py-3 sm:px-[18px]">
              <Status kind={p.key === 'database' || p.key === 'cache' ? 'bad' : 'warn'} className="!whitespace-normal !text-[15px]">{problemTitle(p)}</Status>
              <span>{p.detail}{p.since && ` It started ${since(p.since)} ago.`}</span>
            </div>
          ))}
          <dl className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-5">
            {h.checks.map(c => (
              <div key={c.key} className="-ml-px -mt-px border-l border-t border-ink-800 px-4 py-3 sm:px-[18px]">
                <dt className="text-[13px] text-ink-400">{CHECK_NAMES[c.key]}</dt>
                <dd><Status kind={CHECK_STATES[c.state].kind}>{CHECK_STATES[c.state].word}</Status><div className="text-[13px] text-ink-400">{c.detail}</div></dd>
              </div>
            ))}
          </dl>
        </section>
      )}
      {requests.error && <LoadError what="the request numbers" error={requests.error} onRetry={requests.refresh} className="mb-3.5" />}
      {!r && !requests.error && <Loading what="request numbers" />}
      {r && (
        <div className={requests.stale ? 'opacity-60' : ''}>
          <div className="mb-3.5 grid gap-3.5 xl:grid-cols-2">
            <Panel title="Failed requests" aside={`${num(failures)} of ${num(total)} in ${SPAN[range]}`}>
              <Chart label={`Failed requests in ${SPAN[range]}, ${every(r.stepMinutes)}`} from={r.from} to={r.now} stepMinutes={r.stepMinutes} series={failed} height={210} mark={mark} empty="No requests recorded yet." />
              <p className="mt-1 text-[13px] text-ink-400">Counted {every(r.stepMinutes)}. A request fails when the server can't finish it.</p>
            </Panel>
            <Panel title="Time to answer" aside="Half of all requests are faster than this">
              <Chart label={`Time to answer in ${SPAN[range]}`} from={r.from} to={r.now} stepMinutes={r.stepMinutes} series={median} unit=" ms" format={v => num(Math.round(v))} height={210} floor={40} limit={{ value: r.slowMs, label: 'Players notice from here' }} mark={mark} empty="No requests recorded yet." />
              <p className="mt-1 text-[13px] text-ink-400">Typical time the server needed, not counting the player's own connection.</p>
            </Panel>
          </div>
          <div className="grid items-start gap-3.5 xl:grid-cols-[1.3fr_1fr]">
            <Routes routes={r.routes} slowMs={r.slowMs} />
            <Failures failures={r.failures} />
          </div>
        </div>
      )}
      {maintenance && <AnnounceDialog mode="maintenance" onClose={() => setMaintenance(false)} />}
    </div>
  );
}

const every = (minutes: number) => minutes < 2 ? 'every minute' : minutes < 60 ? `every ${minutes} minutes` : minutes === 60 ? 'every hour' : `every ${Math.round(minutes / 60)} hours`;

function Routes({ routes, slowMs }: { routes: RouteUse[]; slowMs: number }) {
  const [all, setAll] = useState(false);
  const shown = all ? routes : routes.slice(0, 10);
  return (
    <Panel flush title="Requests" aside="Failing ones first, then the busiest">
      {routes.length === 0 && <Empty title="No requests yet" />}
      {routes.length > 0 && (
        <div className="table-scroll">
          <table className="data min-w-[560px]">
            <thead><tr><th>Request</th><th className="num">Count</th><th className="num">Failed</th><th className="num">Time to answer</th></tr></thead>
            <tbody>
              {shown.map(r => (
                <tr key={r.route} className="table-row-hover">
                  <td><b className="font-semibold">{requestName(r.route)}</b><div className="break-all font-mono text-xs text-ink-400">{r.route}</div></td>
                  <td className="num">{num(r.count)}</td>
                  <td className="num">{r.failed > 0 ? <Status kind={r.failed / r.count >= 0.05 ? 'bad' : 'warn'}>{num(r.failed)} ({percent(r.failed / r.count)})</Status> : '0'}</td>
                  <td className="num whitespace-nowrap">{r.median === null ? '—' : r.median >= slowMs ? <Status kind="warn">{num(Math.round(r.median))} ms</Status> : `${num(Math.round(r.median))} ms`}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {routes.length > 10 && <div className="px-4 py-3 sm:px-[18px]"><button type="button" className="btn-secondary btn-sm" onClick={() => setAll(a => !a)}>{all ? 'Show fewer' : `Show all ${routes.length}`}</button></div>}
    </Panel>
  );
}

const percent = (share: number) => share < 0.01 ? 'under 1%' : `${Math.round(share * 100)}%`;

function Failures({ failures }: { failures: Failure[] }) {
  const toast = useToast();
  const copy = async (f: Failure) => {
    const text = [`${f.route}`, `Status ${f.status} at ${f.at}`, f.playerId ? `Player ${f.playerName ?? ''} #${f.playerId}` : null, f.error].filter(Boolean).join('\n');
    try { await navigator.clipboard.writeText(text); toast.push('Details copied.', 'success'); }
    catch { toast.push("The browser didn't allow copying.", 'error'); }
  };
  return (
    <Panel title="Latest failures" aside={failures.length > 0 && plural(failures.length, 'failure')}>
      {failures.length === 0 && <Empty title="Nothing failed" blurb="When a request fails, what went wrong shows up here." />}
      <ul className="divide-y divide-ink-800">
        {failures.map(f => (
          <li key={f.id} className="py-2.5 first:pt-1">
            <div className="flex flex-wrap items-baseline gap-x-2">
              <b>{requestName(f.route)}</b>
              <span className="text-[13px] text-ink-400" title={absoluteTime(f.at)}>{dayOrTime(f.at)}{/\d:\d/.test(dayOrTime(f.at)) ? '' : `, ${clock(new Date(f.at))}`}</span>
              {f.playerId && <span className="text-[13px] text-ink-400">for <Link to={`/players/${f.playerId}`} className="hover:underline">{f.playerName ?? `#${f.playerId}`}</Link></span>}
              <button type="button" className="link ml-auto" onClick={() => copy(f)} aria-label={`Copy the details of ${requestName(f.route)}`}>Copy details</button>
            </div>
            <div className="mt-0.5 line-clamp-3 break-words font-mono text-xs text-ink-400">{f.error ?? `Status ${f.status}, with no message`}</div>
          </li>
        ))}
      </ul>
    </Panel>
  );
}
