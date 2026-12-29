import { Fragment, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { activityNote, activitySentence } from '../lib/activity';
import { del, get, post } from '../lib/api';
import { getMe } from '../lib/auth';
import { announceChange, useChanges } from '../lib/changes';
import { TOKENS, absoluteTime, clock, currencyName, dayHeading, num, relativeTime, shortDate, since } from '../lib/format';
import { isBanned, nameOf, plural, type HistoryItem, type HistoryKind, type PlayerSummary } from '../lib/ops';
import type { PlayerDetail } from '../lib/types';
import { useLive } from '../lib/useLive';
import { AccountTools } from '../components/AccountTools';
import { CloseReportsDialog } from '../components/CloseReportsDialog';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { Loading, LoadError, Panel } from '../components/Panel';
import { usePlayerActions, type Target } from '../components/PlayerActions';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { RequestLog } from '../components/RequestLog';
import { Segmented } from '../components/Segmented';
import { STATUS_CLASS, Status, type StatusKind } from '../components/Status';
import { useToast } from '../components/Toast';

export function Player() {
  const id = Number(useParams().id);
  // Keyed, so nothing typed or loaded for one account can end up on another.
  return Number.isSafeInteger(id) && id > 0
    ? <PlayerPage key={id} id={id} />
    : <Empty title="No such player" cta={<Link to="/players" className="btn-secondary">All players</Link>} />;
}

function PlayerPage({ id }: { id: number }) {
  const act = usePlayerActions();
  const navigate = useNavigate();
  const player = useLive<PlayerDetail>(`/players/${id}`, 30_000);
  const summary = useLive<PlayerSummary>(`/players/${id}/summary`, 15_000);
  useChanges(() => { void player.refresh(); void summary.refresh(); });
  const [closing, setClosing] = useState(false);
  // Deleting can finish after the admin has moved on to another page.
  const here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);

  const p = player.data;
  const s = summary.data;
  if (!p) {
    return player.error
      ? <LoadError what="this player" error={player.error} onRetry={player.refresh} />
      : <Loading what="this player" />;
  }
  const name = nameOf(p);
  const banned = isBanned(p.bannedUntil);
  const reports = s?.openReports ?? [];
  const target: Target = { id, username: p.username, name, isAdmin: p.isAdmin, online: p.online, bannedUntil: p.bannedUntil, roomName: s?.room?.name, reports };
  const stay = since(s?.room?.since);

  return (
    <div>
      <nav aria-label="Where you are" className="mb-2.5 text-[13px] text-ink-400"><Link to="/players" className="link">Players</Link><span className="mx-2">/</span>{name}</nav>
      {(player.error || summary.error) && <LoadError what="the latest about this player" error={(player.error ?? summary.error)!} onRetry={() => { void player.refresh(); void summary.refresh(); }} className="mb-3.5" />}
      <section aria-label="Player" className="card mb-3.5 flex flex-wrap items-center gap-x-[18px] gap-y-3 px-4 py-4 sm:px-[18px]">
        <PlayerAvatar id={id} name={p.profileImageName} displayName={name} size={68} />
        <div className="min-w-0 flex-1 basis-60">
          <h1 className="!text-[26px]">{name}</h1>
          <div className="mt-1 flex flex-wrap items-center gap-x-3 gap-y-1.5">
            {banned
              ? <Status kind="bad" className="!whitespace-normal">Banned until {absoluteTime(p.bannedUntil)}</Status>
              : p.online
                ? <Status kind="ok" className="!whitespace-normal">{s?.room ? `In ${s.room.name} now${stay ? `, for ${stay}` : ''}` : 'Online now'}</Status>
                : <Status kind="off" className="!whitespace-normal">{p.lastSeenAt ? `Offline, last seen ${relativeTime(p.lastSeenAt)}` : 'Has never signed in'}</Status>}
            {reports.length > 0 && <Link to={`/reports?about=player-${id}`} className="badge-banned hover:underline">{plural(reports.length, 'open report')}</Link>}
            {p.isAdmin && <span className="badge-admin">Admin</span>}
            {p.isDeveloper && <span className="badge-neutral">Developer</span>}
            {p.isCommunityTeam && <span className="badge-neutral">Community team</span>}
            {p.isVerified && <span className="badge-neutral">Verified</span>}
            {p.isJunior && <span className="badge-junior">Junior</span>}
            {p.canUsePlex && <span className="badge-neutral">Can use Plex</span>}
          </div>
        </div>
        <div className="flex flex-wrap gap-2">
          {s?.room && <Link to={`/rooms/${s.room.roomId}`} className="btn-secondary">See their room</Link>}
          {p.online && <button type="button" className="btn-secondary" onClick={() => act('move', [target])}>Move to a room…</button>}
          <button type="button" className="btn-secondary" onClick={() => act('give', [target])}>Give an item…</button>
          {p.online && <button type="button" className="btn-secondary" onClick={() => act('kick', [target])}>Kick…</button>}
          {banned && <button type="button" className="btn-secondary" onClick={() => act('unban', [target])}>Lift the ban…</button>}
          <button type="button" className="btn-warn" disabled={p.isAdmin} title={p.isAdmin ? "Admins can't be banned" : undefined} onClick={() => act('ban', [target])}>{banned ? 'Change the ban…' : 'Ban…'}</button>
        </div>
      </section>

      <div className="grid items-start gap-3.5 xl:grid-cols-[1.7fr_1fr]">
        <History id={id} name={name} onCloseReports={reports.length ? () => setClosing(true) : undefined} />
        <div className="grid gap-3.5">
          <Facts p={p} s={s} />
          <Notes id={id} notes={s?.notes ?? null} />
          <AccountTools player={p} onDeleted={() => { if (here.current) navigate('/players', { replace: true }); }} />
        </div>
      </div>
      {closing && <CloseReportsDialog ids={reports} about={name} onClose={() => setClosing(false)} />}
    </div>
  );
}

// ── History ──────────────────────────────────────────────────────────

type Kind = HistoryKind | 'requests';
const KINDS: Array<{ key: Kind; label: string }> = [
  { key: 'all', label: 'Everything' }, { key: 'moderation', label: 'Reports and bans' }, { key: 'rooms', label: 'Rooms' },
  { key: 'purchases', label: 'Purchases' }, { key: 'requests', label: 'Requests' },
];
interface HistoryPage { items: HistoryItem[]; more: boolean }

function History({ id, name, onCloseReports }: { id: number; name: string; onCloseReports?: () => void }) {
  const [kind, setKind] = useState<Kind>('all');
  return (
    <Panel title="History" aside={<Segmented label="History shown" options={KINDS} value={kind} onChange={setKind} />}>
      {kind === 'requests' ? <RequestLog playerId={id} /> : <HistoryList key={kind} id={id} name={name} kind={kind} onCloseReports={onCloseReports} />}
    </Panel>
  );
}

function HistoryList({ id, name, kind, onCloseReports }: { id: number; name: string; kind: HistoryKind; onCloseReports?: () => void }) {
  const base = `/players/${id}/history?kind=${kind}`;
  // Once older rows are open the list holds still, so nothing slips between
  // the refreshed top and the rows below it.
  const [older, setOlder] = useState<HistoryPage | null>(null);
  const { data, error, refresh } = useLive<HistoryPage>(base, older ? 0 : 15_000);
  const [loadingMore, setLoadingMore] = useState(false);
  const toast = useToast();
  useChanges(() => { setOlder(null); void refresh(); });

  if (!data) return error ? <LoadError what="the history" error={error} onRetry={refresh} /> : <Loading what="history" />;
  const items = [...data.items, ...(older?.items ?? [])];
  const more = older ? older.more : data.more;
  const loadMore = async () => {
    setLoadingMore(true);
    try {
      const page = await get<HistoryPage>(`${base}&before=${encodeURIComponent(items[items.length - 1].at)}`);
      setOlder(o => ({ items: [...(o?.items ?? []), ...page.items], more: page.more }));
    } catch (e) {
      toast.push(`Couldn't load older history: ${(e as Error).message}`, 'error');
    } finally {
      setLoadingMore(false);
    }
  };
  if (items.length === 0) {
    return <Empty title="Nothing here yet" blurb={kind === 'moderation' ? 'No reports about them, and no admin has acted on them.' : 'The server keeps this from the day it was updated, for 90 days.'} />;
  }
  return (
    <div>
      <ul>
        {items.map((i, n) => {
          const day = dayHeading(i.at);
          const row = describe(i, id, name);
          return (
            <Fragment key={i.key}>
              {(n === 0 || dayHeading(items[n - 1].at) !== day) && <li className={`pb-1.5 text-[13px] font-semibold text-ink-400 ${n ? 'pt-3.5' : 'pt-1'}`}>{day}</li>}
              <li className="grid grid-cols-[68px_18px_1fr] items-start gap-y-1 border-t border-ink-800 py-2.5 sm:grid-cols-[76px_18px_1fr_auto]">
                <span className="pt-px text-[13px] text-ink-400" title={absoluteTime(i.at)}>{clock(new Date(i.at))}</span>
                <span className={`${STATUS_CLASS[row.kind]} h-5`} />
                <div className="min-w-0">
                  <span className={row.kind === 'off' ? 'font-medium' : 'font-bold'}>{row.title}</span>
                  {row.note && <div className="text-[13px] text-ink-400">{row.note}</div>}
                </div>
                {i.kind === 'report' && !i.resolved && onCloseReports
                  ? <button type="button" className="btn-secondary btn-sm col-start-3 w-fit sm:col-start-4" onClick={onCloseReports}>Close reports…</button>
                  : i.kind === 'room' && i.refId
                    ? <Link to={`/rooms/${i.refId}`} className="btn-secondary btn-sm col-start-3 w-fit sm:col-start-4">See room</Link>
                    : null}
              </li>
            </Fragment>
          );
        })}
      </ul>
      {more && <button type="button" className="btn-secondary mt-2" onClick={loadMore} disabled={loadingMore}>{loadingMore ? 'Loading…' : 'Show older'}</button>}
    </div>
  );
}

function describe(i: HistoryItem, playerId: number, name: string): { kind: StatusKind; title: React.ReactNode; note?: React.ReactNode } {
  switch (i.kind) {
    case 'report':
      return {
        kind: i.resolved ? 'off' : 'bad',
        title: <>Reported by {i.actorId ? <Link to={`/players/${i.actorId}`} className="hover:underline">{i.actorName ?? `#${i.actorId}`}</Link> : 'someone'}</>,
        note: <>{i.text && `“${i.text}”`}{i.resolved && ' Closed.'}</>,
      };
    case 'admin': {
      const entry = { action: i.action ?? '', targetType: 'player', targetId: String(playerId), targetName: name, reason: i.text };
      const note = activityNote(entry);
      return {
        kind: i.action === 'ban_player' ? 'bad' : i.action === 'kick_player' ? 'warn' : 'off',
        title: <>{i.actorName ?? 'An admin'} {activitySentence(entry)}</>,
        note: note && `“${note}”`,
      };
    }
    case 'online': return { kind: 'off', title: 'Came online' };
    case 'offline': return { kind: 'off', title: 'Went offline' };
    case 'room': return { kind: 'off', title: `Joined ${i.text || 'a room'}` };
    case 'purchase':
      return { kind: 'off', title: `Bought ${i.text ?? 'something'}${i.amount ? ` for ${num(i.amount)} ${currencyName(i.currencyType ?? TOKENS)}` : ''}` };
    case 'created': return { kind: 'off', title: 'Account created', note: i.text && `With the sign-up code ${i.text}` };
  }
}

// ── Facts and notes ──────────────────────────────────────────────────

function Facts({ p, s }: { p: PlayerDetail; s: PlayerSummary | null }) {
  const tokens = p.balances.find(b => b.currencyType === TOKENS)?.balance ?? 0;
  const others = p.balances.filter(b => b.currencyType !== TOKENS && b.balance !== 0);
  const facts: Array<[string, React.ReactNode]> = [
    ['Account number', p.id],
    ['Username', `@${p.username}`],
    ['Level', `${p.level} (${num(p.xp)} XP)`],
    ['Tokens', num(tokens)],
    ...others.map(b => [currencyName(b.currencyType), num(b.balance)] as [string, React.ReactNode]),
    ['Joined', shortDate(p.createdAt)],
    ['Last seen', <span title={absoluteTime(p.lastSeenAt)}>{p.online ? 'Online now' : relativeTime(p.lastSeenAt)}</span>],
    ['Email', p.email || 'None'],
    ['Last address', p.lastIp || 'Unknown'],
  ];
  if (s) {
    facts.push(
      ['Times banned', s.lastBan ? `${s.bans}, last on ${shortDate(s.lastBan.at)}${s.lastBan.by ? ` by ${s.lastBan.by}` : ''}` : 'Never'],
      ['Times kicked', s.kicks ? `${s.kicks}, last on ${shortDate(s.lastKickAt)}` : 'Never'],
    );
  }
  return (
    <Panel title="Account">
      <dl className="divide-y divide-ink-800">
        {facts.map(([label, value]) => (
          <div key={label} className="flex justify-between gap-4 py-[7px]">
            <dt className="shrink-0 text-ink-400">{label}</dt>
            <dd className="min-w-0 text-right font-semibold">{value}</dd>
          </div>
        ))}
        {p.bio && <div className="py-[7px]"><dt className="text-ink-400">Bio</dt><dd className="whitespace-pre-line">{p.bio}</dd></div>}
      </dl>
    </Panel>
  );
}

function Notes({ id, notes }: { id: number; notes: PlayerSummary['notes'] | null }) {
  const toast = useToast();
  const me = getMe()?.id;
  const [adding, setAdding] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [deleting, setDeleting] = useState<number | null>(null);
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!text.trim()) return;
    setBusy(true);
    try {
      await post(`/players/${id}/notes`, { Text: text.trim() });
      setText('');
      setAdding(false);
      announceChange();
    } catch (err) {
      toast.push(`The note wasn't saved: ${(err as Error).message}`, 'error');
    } finally {
      setBusy(false);
    }
  };
  return (
    <Panel title="Notes for admins" aside={!adding && <button type="button" className="link" onClick={() => setAdding(true)}>Add a note</button>}>
      {adding && (
        <form onSubmit={save} className="mb-3">
          <textarea autoFocus aria-label="New note" value={text} onChange={e => setText(e.target.value)} rows={3} maxLength={1000} className="input" placeholder="What should other admins know?" />
          <div className="mt-2 flex gap-2">
            <button type="submit" className="btn-primary btn-sm" disabled={busy || !text.trim()}>{busy ? 'Saving…' : 'Save note'}</button>
            <button type="button" className="btn-secondary btn-sm" onClick={() => { setAdding(false); setText(''); }} disabled={busy}>Cancel</button>
          </div>
        </form>
      )}
      {notes?.length === 0 && !adding && <p className="text-ink-400">No notes. Only admins see them.</p>}
      <ul className="space-y-3">
        {notes?.map(n => (
          <li key={n.id}>
            <div className="flex items-baseline gap-2"><b>{n.by ?? `#${n.adminPlayerId}`}</b><span className="text-[13px] text-ink-400" title={absoluteTime(n.createdAt)}>{shortDate(n.createdAt)}</span>
              <button type="button" className="link ml-auto !font-medium" onClick={() => setDeleting(n.id)} aria-label={`Delete the note by ${n.adminPlayerId === me ? 'you' : n.by ?? 'an admin'}`}>Delete</button></div>
            <div className="whitespace-pre-line">{n.text}</div>
          </li>
        ))}
      </ul>
      <Confirm
        open={deleting !== null}
        onClose={() => setDeleting(null)}
        title="Delete this note"
        body="It disappears for every admin. The admin activity keeps a record of what it said."
        confirmLabel="Delete note"
        destructive
        onConfirm={async () => {
          try { await del(`/notes/${deleting}`); announceChange(); }
          catch (e) { toast.push(`The note wasn't deleted: ${(e as Error).message}`, 'error'); }
        }}
      />
    </Panel>
  );
}
