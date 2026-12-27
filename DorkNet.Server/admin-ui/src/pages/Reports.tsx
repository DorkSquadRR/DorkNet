import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useChanges } from '../lib/changes';
import { absoluteTime, relativeTime } from '../lib/format';
import { nameOf, plural, type Person, type QueuedReport } from '../lib/ops';
import { groupReports, type ReportGroup } from '../lib/reports';
import { useLive } from '../lib/useLive';
import { CloseReportsDialog } from '../components/CloseReportsDialog';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { usePlayerActions, type Target } from '../components/PlayerActions';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { Segmented } from '../components/Segmented';
import { Status } from '../components/Status';

const STATES = [{ key: 'open', label: 'Open' }, { key: 'closed', label: 'Closed' }] as const;
const TAKE = 200;

export function Reports() {
  const [params, setParams] = useSearchParams();
  const state = params.get('state') === 'closed' ? 'closed' : 'open';
  const about = params.get('about');
  const { data, error, refresh } = useLive<QueuedReport[]>(`/reports/queue?state=${state}&take=${TAKE}${about ? `&about=${encodeURIComponent(about)}` : ''}`, 15_000);
  useChanges(refresh);
  const [closing, setClosing] = useState<{ ids: number[]; about: string } | null>(null);
  const all = groupReports(data ?? []);
  const groups = about ? all.filter(g => g.key === about) : all;
  const setState = (s: 'open' | 'closed') => setParams(s === 'open' ? {} : { state: s }, { replace: true });

  return (
    <div>
      <PageHeader
        title="Reports"
        note={data && (state === 'open' ? `${plural(data.length, 'open report')}, the most reported first` : `The last ${plural(data.length, 'closed report')}`)}
        actions={<Segmented label="Which reports" options={STATES} value={state} onChange={setState} />}
      />
      {about && (
        <p className="mb-3 text-[13px] text-ink-400">Showing one {about.split('-')[0]} only. <button type="button" className="link" onClick={() => setState(state)}>Show all reports</button></p>
      )}
      {error && <LoadError what="the reports" error={error} onRetry={refresh} className="mb-3.5" />}
      {!data && !error && <Loading what="reports" />}
      {data && groups.length === 0 && (
        <div className="card">
          <Empty
            title={state === 'open' ? 'No open reports' : 'No closed reports'}
            blurb={about && state === 'open' ? 'They may have been closed already.' : state === 'open' ? 'When someone reports a player, room, invention or event in the game, it shows up here.' : 'Reports you close move here.'}
            cta={about && state === 'open' && <button type="button" className="btn-secondary" onClick={() => setParams({ about, state: 'closed' }, { replace: true })}>Look in closed reports</button>}
          />
        </div>
      )}
      <div className="grid gap-3.5">
        {groups.map(g => <Group key={g.key} group={g} open={state === 'open'} onClose={a => setClosing({ ids: g.reports.map(r => r.id), about: a })} />)}
      </div>
      {closing && <CloseReportsDialog {...closing} onClose={() => setClosing(null)} />}
    </div>
  );
}

const personLink = (p: Person | null) => p ? <Link to={`/players/${p.id}`} className="font-medium hover:underline">{p.name}</Link> : 'someone';

function Group({ group, open, onClose }: { group: ReportGroup; open: boolean; onClose: (about: string) => void }) {
  const act = usePlayerActions();
  const { reports } = group;
  const r = reports[0];
  const isPlayer = r.targetType === 'player';
  const about = r.targetName ?? r.player?.name ?? `#${r.targetId}`;
  const p = r.player;
  // For anything but a player, the person to act on is whoever made it.
  const target: Target | null = p && { id: p.id, username: p.username, name: p.name, online: r.online, roomName: r.nowInRoom, reports: open ? reports.map(x => x.id) : undefined };
  return (
    <section className="card p-4 sm:px-[18px]" aria-label={`Reports about ${about}`}>
      <div className="flex flex-wrap items-center gap-x-3.5 gap-y-3">
        <PlayerAvatar id={p?.id ?? r.targetId} name={isPlayer ? p?.profileImageName : null} displayName={about} size={42} />
        <div className="min-w-0 flex-1 basis-56">
          <h2 className="!text-[17px]">
            {isPlayer ? <Link to={`/players/${r.targetId}`} className="hover:underline">{about}</Link>
              : r.targetType === 'room' ? <>The room <Link to={`/rooms/${r.targetId}`} className="hover:underline">{about}</Link></>
              : <>The {r.targetType} {about}</>}
          </h2>
          <div className="flex flex-wrap items-center gap-x-3 text-[13px] text-ink-400">
            <span>{plural(reports.length, 'report')}</span>
            {!isPlayer && p && <span>Made by {personLink(p)}</span>}
            {p && <Status kind={r.online ? 'ok' : 'off'}>{r.online ? (r.nowInRoom ? `In ${r.nowInRoom} now` : 'Online now') : 'Offline'}</Status>}
          </div>
        </div>
        {open && (
          <div className="flex flex-wrap gap-2">
            {target && <button type="button" className="btn-warn" onClick={() => act('ban', [target])}>Ban{isPlayer ? '' : ` ${target.name}`}…</button>}
            {target && r.online && <button type="button" className="btn-secondary" onClick={() => act('kick', [target])}>Kick…</button>}
            <button type="button" className="btn-secondary" onClick={() => onClose(about)}>{reports.length > 1 ? 'Close them…' : 'Close…'}</button>
          </div>
        )}
      </div>
      <ul className="mt-3 divide-y divide-ink-800 border-t border-ink-800">
        {reports.map(x => (
          <li key={x.id} className="py-2.5 last:pb-0">
            <div className="whitespace-pre-line break-words">{x.message ? `“${x.message}”` : 'No message.'}</div>
            <div className="text-[13px] text-ink-400">
              From {personLink(x.reporter)}, <span title={absoluteTime(x.createdAt)}>{relativeTime(x.createdAt)}</span>
              {x.roomName && <>, in {x.roomId ? <Link to={`/rooms/${x.roomId}`} className="hover:underline">{x.roomName}</Link> : x.roomName}</>}
            </div>
            {x.resolvedAt && (
              <div className="mt-1 text-[13px] text-ink-400">
                Closed by {x.resolver ? nameOf({ displayName: x.resolver.name, username: x.resolver.username }) : 'an admin'} <span title={absoluteTime(x.resolvedAt)}>{relativeTime(x.resolvedAt)}</span>{x.resolutionNote && `: “${x.resolutionNote}”`}
              </div>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}
