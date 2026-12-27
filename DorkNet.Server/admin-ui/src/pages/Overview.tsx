import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router';
import { activitySentence } from '../lib/activity';
import { useChanges } from '../lib/changes';
import { clock, dayOrTime, num, relativeTime } from '../lib/format';
import {
  CHECK_NAMES, CHECK_STATES, nameOf, problemTitle,
  type ActivityPage, type Health, type Overview as OverviewData, type OverviewRange, type PlayerBan, type QueuedReport,
} from '../lib/ops';
import type { Instance } from '../lib/types';
import { groupReports } from '../lib/reports';
import { useLive } from '../lib/useLive';
import { Chart, Legend, type Series } from '../components/Chart';
import { CloseReportsDialog } from '../components/CloseReportsDialog';
import { Empty } from '../components/Empty';
import { LiveRoomsTable } from '../components/LiveRooms';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { usePlayerActions } from '../components/PlayerActions';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { Segmented } from '../components/Segmented';
import { Status } from '../components/Status';

const RANGES: Array<{ key: OverviewRange; label: string }> = [
  { key: '1h', label: '1 hour' }, { key: '24h', label: '24 hours' }, { key: '7d', label: '7 days' }, { key: '30d', label: '30 days' },
];
const COMPARED: Record<OverviewRange, string> = { '1h': 'Same time last week', '24h': 'Same time last week', '7d': 'The week before', '30d': 'The 30 days before' };
const SPAN: Record<OverviewRange, string> = { '1h': 'the last hour', '24h': 'the last 24 hours', '7d': 'the last 7 days', '30d': 'the last 30 days' };

export function Overview() {
  const [range, setRange] = useState<OverviewRange>('24h');
  return (
    <div>
      <PageHeader
        title="Overview"
        note={<Now />}
        actions={<Segmented label="Time shown" options={RANGES} value={range} onChange={setRange} />}
      />
      <Checks />
      <div className="mb-3.5 grid gap-3.5 xl:grid-cols-[1.62fr_1fr]">
        <PlayersOnline range={range} />
        <NeedsYou />
      </div>
      <div className="grid items-start gap-3.5 xl:grid-cols-[1.62fr_1fr]">
        <LiveNow />
        <RecentActivity />
      </div>
    </div>
  );
}

function Now() {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = window.setInterval(() => setNow(new Date()), 10_000);
    return () => window.clearInterval(id);
  }, []);
  return <>{now.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' })}, {clock(now)}. Updates by itself.</>;
}

function Checks() {
  const { data, error, refresh } = useLive<Health>('/health', 15_000);
  if (!data) return error ? <LoadError what="the server's state" error={error} onRetry={refresh} className="mb-3.5" /> : <div className="card mb-3.5 h-[84px]" />;
  return (
    <section aria-label="Server state" className="card mb-3.5 overflow-hidden">
      {error && <div role="alert" className="bg-[rgb(var(--danger-tint))] px-[18px] py-3 text-danger">Can't reach the server. This is how it was at {clock(new Date(data.checkedAt))}.</div>}
      {data.problems.map(p => (
        <div key={p.key} className="flex flex-wrap items-center gap-x-3.5 gap-y-1.5 border-b border-warn/20 bg-[rgb(var(--warn-tint))] px-4 py-3 sm:px-[18px]">
          <Status kind={p.key === 'database' || p.key === 'cache' ? 'bad' : 'warn'} className="!whitespace-normal !text-[15px]">{problemTitle(p)}</Status>
          <span>{p.detail}{p.since && ` Started ${startedAt(p.since)}.`}</span>
          <Link to="/health" className="btn-secondary btn-sm sm:ml-auto">See server health</Link>
        </div>
      ))}
      <dl className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-5">
        {data.checks.map(c => {
          const state = CHECK_STATES[c.state];
          return (
            <div key={c.key} className="-ml-px -mt-px border-l border-t border-ink-800 px-4 py-3 sm:px-[18px]">
              <dt className="text-[13px] text-ink-400">{CHECK_NAMES[c.key]}</dt>
              <dd><Status kind={state.kind}>{state.word}</Status><div className="text-[13px] text-ink-400">{c.detail}</div></dd>
            </div>
          );
        })}
      </dl>
    </section>
  );
}

const startedAt = (iso: string) => {
  const when = dayOrTime(iso);
  return when === 'Yesterday' ? `yesterday at ${clock(new Date(iso))}` : /\d:\d/.test(when) ? `at ${when}` : `on ${when}`;
};

function PlayersOnline({ range }: { range: OverviewRange }) {
  const { data, error, stale, refresh } = useLive<OverviewData>(`/overview?range=${range}`, 60_000);
  useChanges(refresh);
  const series = useMemo<Series[]>(() => data ? [
    { label: COMPARED[range], values: data.before, colour: 'before' },
    { label: 'Now', values: data.players, colour: 'main', area: true },
  ].filter(s => s.colour === 'main' || s.values.some(v => v !== null)) as Series[] : [], [data, range]);
  const peakAt = data && (range === '7d' || range === '30d'
    ? new Date(data.peakAt).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' })
    : clock(new Date(data.peakAt)));
  return (
    <Panel title="Players online" aside={series.length > 1 && <Legend series={[...series].reverse()} />}>
      {error && !data && <LoadError what="the chart" error={error} onRetry={refresh} />}
      {!data && !error && <Loading what="the chart" />}
      {data && (
        <div className={stale ? 'opacity-60' : ''}>
          <div className="-mt-1 mb-2 flex flex-wrap items-end gap-x-8 gap-y-2">
            <div><span className="text-5xl font-bold leading-none" style={{ fontVariantNumeric: 'normal' }}>{num(data.online)}</span> <span className="text-[13px] text-ink-400">online now</span></div>
            <Figure value={data.peak} label={data.peak > 0 ? `at the busiest, ${peakAt}` : 'at the busiest'} />
            <Figure value={data.played} label={`played in ${SPAN[range]}`} />
            <Figure value={data.newAccounts} label={data.newAccounts === 1 ? 'new account' : 'new accounts'} />
          </div>
          <Chart label={`Players online in ${SPAN[range]}`} from={data.from} to={data.now} stepMinutes={data.stepMinutes} series={series} height={292} empty="No numbers recorded yet. The server starts counting when it starts." />
          {data.players.filter(v => v !== null).length < data.players.length / 2 && (
            <p className="mt-1 text-[13px] text-ink-400">The line starts where the server started keeping count.</p>
          )}
        </div>
      )}
    </Panel>
  );
}

function Figure({ value, label }: { value: number; label: string }) {
  return <div><b className="text-lg leading-tight">{num(value)}</b> <span className="text-[13px] text-ink-400">{label}</span></div>;
}

// Bans an admin has decided to let run out, so they stop asking. Kept in
// this browser; the date is part of the key because a new ban is a new
// decision.
const SEEN_BANS = 'dorknet.admin.bans-seen';
const banKey = (b: PlayerBan) => `${b.id}@${b.bannedUntil}`;
function readSeen(): string[] {
  try { return JSON.parse(localStorage.getItem(SEEN_BANS) ?? '[]') as string[]; } catch { return []; }
}

function NeedsYou() {
  const act = usePlayerActions();
  const reports = useLive<QueuedReport[]>('/reports/queue?state=open', 15_000);
  const bans = useLive<PlayerBan[]>('/bans?endingHours=24', 60_000);
  useChanges(() => { void reports.refresh(); void bans.refresh(); });
  const [seen, setSeen] = useState(readSeen);
  const [closing, setClosing] = useState<{ ids: number[]; about: string } | null>(null);
  const groups = groupReports(reports.data ?? []);
  const ending = (bans.data ?? []).filter(b => !seen.includes(banKey(b)));
  const letEnd = (b: PlayerBan) => {
    // Only bans still coming up are worth remembering.
    const next = [...seen.filter(k => new Date(k.slice(k.indexOf('@') + 1)).getTime() > Date.now()), banKey(b)];
    setSeen(next);
    try { localStorage.setItem(SEEN_BANS, JSON.stringify(next)); } catch { /* it asks again next time */ }
  };
  const error = reports.error ?? bans.error;
  const loaded = reports.data && bans.data;
  const open = reports.data?.length ?? 0;

  return (
    <Panel title="Needs you" aside={open > 0 && <Link to="/reports" className="link">{open === 1 ? 'Open the report' : `All ${open} reports`}</Link>}>
      {error && <LoadError what="reports and bans" error={error} onRetry={() => { void reports.refresh(); void bans.refresh(); }} />}
      {!loaded && !error && <Loading what="reports" />}
      {loaded && groups.length === 0 && ending.length === 0 && <Empty title="Nothing to do" blurb="New reports, and bans about to end, show up here." />}
      <ul className="divide-y divide-ink-800">
        {groups.slice(0, 4).map(({ key, reports: list }) => {
          const r = list[0];
          const about = r.targetName ?? r.player?.name ?? `#${r.targetId}`;
          const person = r.targetType === 'player' ? r.player : null;
          const target = person && { id: person.id, username: person.username, name: person.name, online: r.online, roomName: r.nowInRoom, reports: list.map(x => x.id) };
          return (
            <li key={key} className="flex gap-3 py-3 first:pt-1">
              <PlayerAvatar id={r.player?.id ?? r.targetId} name={person?.profileImageName} displayName={about} size={34} />
              <div className="min-w-0 flex-1">
                <b>{r.targetType === 'player' ? about : `The ${r.targetType} ${about}`}, reported {list.length > 1 ? `${list.length} times` : `by ${r.reporter?.name ?? 'someone'}`}</b>
                <div className="mb-2 mt-px line-clamp-2 text-[13px] text-ink-400">
                  {r.message ? `“${r.message}” ` : ''}{r.roomName ? `In ${r.roomName}, ` : ''}{relativeTime(r.createdAt)}.{r.nowInRoom && person ? ` In ${r.nowInRoom} right now.` : ''}
                </div>
                <div className="flex flex-wrap gap-1.5">
                  {target && <button type="button" className="btn-warn btn-sm" onClick={() => act('ban', [target])}>Ban…</button>}
                  {target && r.online && <button type="button" className="btn-secondary btn-sm" onClick={() => act('kick', [target])}>Kick…</button>}
                  <Link to={`/reports?about=${key}`} className="btn-secondary btn-sm">Review</Link>
                  <button type="button" className="btn-secondary btn-sm" onClick={() => setClosing({ ids: list.map(x => x.id), about })}>Dismiss…</button>
                </div>
              </div>
            </li>
          );
        })}
        {ending.slice(0, 3).map(b => (
          <li key={banKey(b)} className="flex gap-3 py-3 first:pt-1">
            <PlayerAvatar id={b.id} name={b.profileImageName} displayName={nameOf(b)} size={34} />
            <div className="min-w-0 flex-1">
              <b>The ban on {nameOf(b)} ends {relativeTime(b.bannedUntil)}</b>
              <div className="mb-2 mt-px text-[13px] text-ink-400">
                {b.bannedBy ? `Banned by ${b.bannedBy}` : 'Banned'}{b.reason ? `: “${b.reason}”` : ''}. Ends at {clock(new Date(b.bannedUntil))}.
              </div>
              <div className="flex flex-wrap gap-1.5">
                <button type="button" className="btn-secondary btn-sm" onClick={() => act('ban', [{ id: b.id, username: b.username, name: nameOf(b), bannedUntil: b.bannedUntil }])}>Extend…</button>
                <button type="button" className="btn-secondary btn-sm" onClick={() => letEnd(b)}>Let it end</button>
              </div>
            </div>
          </li>
        ))}
      </ul>
      {closing && <CloseReportsDialog {...closing} onClose={() => setClosing(null)} />}
    </Panel>
  );
}

function LiveNow() {
  const { data, error, refresh } = useLive<Instance[]>('/instances', 10_000);
  useChanges(refresh);
  return (
    <Panel flush title="Live rooms" aside={<Link to="/live" className="link">{data && data.length > 5 ? `All ${data.length} live rooms` : 'All live rooms'}</Link>}>
      {error && !data && <div className="px-4 pb-4"><LoadError what="the live rooms" error={error} onRetry={refresh} /></div>}
      {!data && !error && <Loading what="rooms" />}
      {data?.length === 0 && <Empty title="No live rooms" blurb="A room shows up here as soon as someone is in it." />}
      {data && data.length > 0 && <LiveRoomsTable rooms={data} limit={5} />}
    </Panel>
  );
}

function RecentActivity() {
  const { data, error, refresh } = useLive<ActivityPage>('/activity?take=7', 20_000);
  useChanges(refresh);
  return (
    <Panel title="Admin activity" aside={<Link to="/activity" className="link">Full history</Link>}>
      {error && !data && <LoadError what="the activity" error={error} onRetry={refresh} />}
      {!data && !error && <Loading what="activity" />}
      {data?.items.length === 0 && <Empty title="Nothing yet" blurb="What admins do shows up here." />}
      <ul className="divide-y divide-ink-800">
        {data?.items.map(i => (
          <li key={i.id} className="grid grid-cols-[76px_1fr] py-[7.5px] first:pt-1">
            <span className="text-[13px] text-ink-400">{dayOrTime(i.at)}</span>
            <span><b>{i.adminName ?? `#${i.adminId}`}</b> {activitySentence(i, { players: data.playerNames, rooms: data.roomNames })}</span>
          </li>
        ))}
      </ul>
    </Panel>
  );
}

