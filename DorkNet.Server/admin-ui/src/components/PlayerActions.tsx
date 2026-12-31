import { createContext, useCallback, useContext, useEffect, useId, useMemo, useRef, useState } from 'react';
import { api, post } from '../lib/api';
import { announceChange } from '../lib/changes';
import { absoluteTime } from '../lib/format';
import { isBanned, plural, type SearchResults } from '../lib/ops';
import type { Instance } from '../lib/types';
import { useLive } from '../lib/useLive';
import { EMPTY_GIFT, GiftFields, giftBody, giftProblem, type GiftDraft } from './GiftFields';
import { Modal } from './Modal';
import { PlayerPicker } from './PlayerPicker';
import { useToast } from './Toast';
import { X } from './Icons';

// What an action needs to know about the player it is for. Anything left
// out is unknown, not false.
export interface Target {
  id: number;
  username: string;
  name: string;
  isAdmin?: boolean;
  online?: boolean;
  bannedUntil?: string | null;
  roomName?: string | null;
  // Open reports about them; banning or kicking can close these too.
  reports?: number[];
}

export type ActionKind = 'kick' | 'ban' | 'unban' | 'move' | 'give' | 'password';
type Open = (kind: ActionKind, targets: Target[], done?: () => void) => void;

const Ctx = createContext<Open>(() => {});
export const usePlayerActions = () => useContext(Ctx);

// Every page and the search box act on players through these dialogs, for
// one player or many at once.
export function PlayerActionsProvider({ children }: { children: React.ReactNode }) {
  const [current, setCurrent] = useState<{ kind: ActionKind; targets: Target[]; done?: () => void; key: number } | null>(null);
  const open = useCallback<Open>((kind, targets, done) => setCurrent({ kind, targets, done, key: Date.now() }), []);
  const close = () => setCurrent(null);
  const finished = () => { announceChange(); current?.done?.(); };
  const props = current && { key: current.key, targets: current.targets, onClose: close, onChanged: finished };
  return (
    <Ctx.Provider value={open}>
      {children}
      {current?.kind === 'kick' && <KickDialog {...props!} key={current.key} />}
      {current?.kind === 'ban' && <BanDialog {...props!} key={current.key} />}
      {current?.kind === 'unban' && <UnbanDialog {...props!} key={current.key} />}
      {current?.kind === 'move' && <MoveDialog {...props!} key={current.key} />}
      {current?.kind === 'give' && <GiveDialog {...props!} key={current.key} />}
      {current?.kind === 'password' && <PasswordDialog {...props!} key={current.key} />}
    </Ctx.Provider>
  );
}

interface DialogProps { targets: Target[]; onClose: () => void; onChanged: () => void }

const names = (t: Target[]) => (t.length === 1 ? t[0].name : plural(t.length, 'player'));

// Runs one request per player and keeps the dialog open on the ones that
// didn't work, so they can be tried again.
function EachDialog({ title, targets, skipped, action, done, run, ready = true, destructive, size, children, onClose, onChanged }: DialogProps & {
  title: string;
  // Players left out from the start, with why.
  skipped?: string | null;
  // The button, such as "Ban".
  action: string;
  // The message afterwards, such as "Banned".
  done: string;
  run: (t: Target) => Promise<unknown>;
  ready?: boolean;
  destructive?: boolean;
  size?: 'sm' | 'md' | 'lg';
  children?: React.ReactNode;
}) {
  const toast = useToast();
  const [finished, setFinished] = useState<ReadonlySet<number>>(new Set());
  const [failed, setFailed] = useState<Array<{ target: Target; error: string }>>([]);
  const [progress, setProgress] = useState<number | null>(null);
  const stop = useRef(false);
  const busy = progress !== null;
  const many = targets.length > 1;
  const todo = targets.filter(t => !finished.has(t.id));

  const go = async () => {
    stop.current = false;
    const problems: typeof failed = [];
    const worked: number[] = [];
    setFailed([]);
    for (let i = 0; i < todo.length && !stop.current; i++) {
      setProgress(i);
      try { await run(todo[i]); worked.push(todo[i].id); }
      catch (e) { problems.push({ target: todo[i], error: (e as Error).message }); }
    }
    const ok = worked.length;
    setProgress(null);
    // A request that timed out may have gone through all the same.
    onChanged();
    if (ok > 0) toast.push(`${done} ${ok === 1 && todo.length === 1 ? todo[0].name : plural(ok, 'player')}.`, 'success');
    if (ok === todo.length) { onClose(); return; }
    setFinished(new Set([...finished, ...worked]));
    setFailed(problems);
  };

  return (
    <Modal
      title={title}
      open
      size={size}
      onClose={() => { if (busy) stop.current = true; else onClose(); }}
      footer={<>
        {busy && many && <span className="mr-auto text-[13px] text-ink-400" role="status">{(progress ?? 0) + 1} of {todo.length}</span>}
        <button type="button" className="btn-secondary" disabled={busy && !many} onClick={() => { if (busy) stop.current = true; else onClose(); }}>{busy && many ? 'Stop' : 'Cancel'}</button>
        <button type="button" className={destructive ? 'btn-danger' : 'btn-primary'} disabled={busy || !ready || todo.length === 0} onClick={go}>
          {busy ? 'Working…' : failed.length ? `Try again for ${names(todo)}` : `${action} ${names(todo)}`}
        </button>
      </>}
    >
      <div className="space-y-4">
        {skipped && <p className="rounded-md bg-[rgb(var(--warn-tint))] px-3 py-2 text-[13.5px] text-warn">{skipped}</p>}
        {failed.length > 0 && (
          <div role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">
            {failed.map(f => <div key={f.target.id}>{many && <b>{f.target.name}: </b>}{f.error}</div>)}
          </div>
        )}
        {todo.length > 1 && <NameList targets={todo} />}
        {/* What is being sent can't change halfway through the list. */}
        <fieldset disabled={busy} className="min-w-0 space-y-4">{children}</fieldset>
      </div>
    </Modal>
  );
}

function NameList({ targets }: { targets: Target[] }) {
  const shown = targets.slice(0, 12).map(t => t.name);
  return <p className="text-ink-200">{shown.join(', ')}{targets.length > 12 && ` and ${targets.length - 12} more`}</p>;
}

// Offered with a ban or kick that settles what was reported.
function CloseReports({ targets, value, onChange }: { targets: Target[]; value: boolean; onChange: (v: boolean) => void }) {
  const count = targets.reduce((n, t) => n + (t.reports?.length ?? 0), 0);
  if (count === 0) return null;
  return (
    <label className="flex items-center gap-2.5">
      <input type="checkbox" checked={value} onChange={e => onChange(e.target.checked)} />
      Also close {count === 1 ? 'the open report' : `${count} open reports`} about {names(targets)}
    </label>
  );
}

// The player is dealt with by now, so a failure here is worth a message but
// must not offer to kick or ban them again.
function useCloseReports() {
  const toast = useToast();
  return async (t: Target, note: string) => {
    if (!t.reports?.length) return;
    try { await post('/reports/close', { Ids: t.reports, Note: note }); }
    catch (e) { toast.push(`The reports about ${t.name} are still open: ${(e as Error).message}`, 'error'); }
  };
}

function KickDialog({ targets, ...rest }: DialogProps) {
  const [reason, setReason] = useState('');
  const [close, setClose] = useState(true);
  const closeReports = useCloseReports();
  const here = useMemo(() => targets.filter(t => t.online !== false), [targets]);
  const away = targets.length - here.length;
  return (
    <EachDialog
      {...rest}
      targets={here}
      size="sm"
      title={`Kick ${names(targets)}`}
      action="Kick"
      done="Kicked"
      skipped={away === 0 ? null : here.length === 0 ? `${names(targets)} ${targets.length === 1 ? "isn't" : "aren't"} online.` : `${plural(away, 'player')} left out: not online.`}
      run={async t => {
        await post(`/players/${t.id}/kick`, { Reason: reason.trim() });
        if (close) await closeReports(t, 'Kicked the player');
      }}
    >
      <p className="text-ink-200">They leave their room at once and can come straight back. Ban them to keep them out.</p>
      <label className="block">
        <span className="label mb-1 block">Message to the player (optional)</span>
        <input value={reason} onChange={e => setReason(e.target.value)} placeholder="Kicked by an admin." className="input" />
      </label>
      <CloseReports targets={here} value={close} onChange={setClose} />
    </EachDialog>
  );
}

const LENGTHS = [[1, '1 day'], [3, '3 days'], [7, '7 days'], [30, '30 days'], [365, '1 year'], [0, 'Other']] as const;

function BanDialog({ targets, ...rest }: DialogProps) {
  const [length, setLength] = useState<number>(7);
  const [custom, setCustom] = useState('14');
  const [reason, setReason] = useState('');
  const [message, setMessage] = useState('');
  const [close, setClose] = useState(true);
  const closeReports = useCloseReports();
  const allowed = useMemo(() => targets.filter(t => !t.isAdmin), [targets]);
  const admins = targets.length - allowed.length;
  const days = length || Number(custom);
  const valid = Number.isInteger(days) && days >= 1 && days <= 3650;
  const already = targets.length === 1 && isBanned(targets[0].bannedUntil) ? targets[0].bannedUntil : null;
  const until = valid ? new Date(Date.now() + days * 86_400_000).toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }) : null;
  return (
    <EachDialog
      {...rest}
      targets={allowed}
      size="md"
      title={already ? `Change the ban on ${names(targets)}` : `Ban ${names(targets)}`}
      action="Ban"
      done="Banned"
      destructive
      ready={valid}
      skipped={admins === 0 ? null : allowed.length === 0 ? "Admins can't be banned. Remove the admin role first." : `${plural(admins, 'admin')} left out: admins can't be banned.`}
      run={async t => {
        await post(`/players/${t.id}/ban`, { DurationDays: days, Reason: reason.trim(), PlayerMessage: message.trim() });
        if (close) await closeReports(t, 'Banned the player');
      }}
    >
      {already && <p className="text-ink-200">Banned until {absoluteTime(already)} now. The new length counts from today and replaces that.</p>}
      <fieldset>
        <legend className="label mb-1.5">For how long</legend>
        <div className="flex flex-wrap gap-2">
          {LENGTHS.map(([value, label]) => (
            <label key={label} className={`btn cursor-pointer has-[:focus-visible]:outline has-[:focus-visible]:outline-2 has-[:focus-visible]:outline-brand-300 ${length === value ? 'bg-tint text-tint-text' : 'border-ink-700 hover:bg-ink-850'}`}>
              <input type="radio" name="ban-length" className="sr-only" checked={length === value} onChange={() => setLength(value)} />
              {label}
            </label>
          ))}
          {length === 0 && (
            <label className="flex items-center gap-2"><input aria-label="Days" inputMode="numeric" value={custom} onChange={e => setCustom(e.target.value)} className="input w-20" /> days</label>
          )}
        </div>
        <p className="mt-1.5 text-[13px] text-ink-400">{until ? `Until ${until}. They are signed out right away.` : 'Enter 1 to 3,650 days.'}</p>
      </fieldset>
      <label className="block">
        <span className="label mb-1 block">Why (for other admins)</span>
        <input value={reason} onChange={e => setReason(e.target.value)} placeholder="Cheating in Paintball" className="input" data-autofocus />
      </label>
      <label className="block">
        <span className="label mb-1 block">What the player reads in the game (optional)</span>
        <input value={message} onChange={e => setMessage(e.target.value)} maxLength={1000} placeholder="Cheating" className="input" />
      </label>
      <CloseReports targets={allowed} value={close} onChange={setClose} />
    </EachDialog>
  );
}

function UnbanDialog(props: DialogProps) {
  const [reason, setReason] = useState('');
  return (
    <EachDialog
      {...props}
      size="sm"
      title={`Lift the ban on ${names(props.targets)}`}
      action="Let in"
      done="Lifted the ban on"
      run={t => post(`/players/${t.id}/unban`, { Reason: reason.trim() })}
    >
      <p className="text-ink-200">They can sign in again right away.</p>
      <label className="block">
        <span className="label mb-1 block">Why (optional, for other admins)</span>
        <input value={reason} onChange={e => setReason(e.target.value)} className="input" />
      </label>
    </EachDialog>
  );
}

type Destination = { key: string; run: (t: Target) => Promise<unknown> };

function MoveDialog({ targets, ...rest }: DialogProps) {
  const [to, setTo] = useState<Destination | null>(null);
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const group = useId();
  useEffect(() => {
    const t = window.setTimeout(() => setQuery(text.trim()), 200);
    return () => window.clearTimeout(t);
  }, [text]);
  const live = useLive<Instance[]>('/instances', 10_000);
  const search = useLive<SearchResults>(query ? `/search?q=${encodeURIComponent(query)}` : null);
  const here = useMemo(() => targets.filter(t => t.online !== false), [targets]);
  const away = targets.length - here.length;
  const moving = new Set(here.map(t => t.id));

  const option = (key: string, name: string, note: string, run: Destination['run'], disabled = false) => (
    <label key={key} className={`flex items-center gap-3 border-b border-ink-800 px-3 py-2 last:border-0 ${disabled ? 'opacity-60' : 'cursor-pointer hover:bg-ink-850'} ${to?.key === key ? 'bg-sel' : ''}`}>
      <input type="radio" name={group} checked={to?.key === key} disabled={disabled} onChange={() => setTo({ key, run })} />
      <span className="min-w-0 flex-1"><b className="font-semibold">{name}</b> <span className="text-[13px] text-ink-400">{note}</span></span>
    </label>
  );

  return (
    <EachDialog
      {...rest}
      targets={here}
      title={`Move ${names(targets)}`}
      action="Move"
      done="Moved"
      ready={to !== null}
      skipped={away === 0 ? null : here.length === 0 ? `${names(targets)} ${targets.length === 1 ? "isn't" : "aren't"} online.` : `${plural(away, 'player')} left out: not online.`}
      run={t => to!.run(t)}
    >
      <div>
        <div className="label mb-1">Rooms with players in them</div>
        <div className="max-h-52 overflow-y-auto rounded-md border border-ink-800">
          {live.error && !live.data && <div className="p-3 text-[13px] text-danger">Couldn't load the live rooms: {live.error}</div>}
          {!live.data && !live.error && <div className="p-3 text-[13px] text-ink-400">Loading rooms…</div>}
          {live.data?.length === 0 && <div className="p-3 text-[13px] text-ink-400">No live rooms.</div>}
          {live.data?.map(i => {
            const others = i.participants.filter(p => !moving.has(p.id)).length;
            const full = others + here.length > i.maxCapacity;
            return option(
              i.roomInstanceId, i.roomName,
              `${i.isPrivate ? 'private, ' : ''}${i.participants.length} of ${i.maxCapacity} players${full ? ', not enough space' : ''}`,
              t => api(`/rooms/${i.roomId}/instances/${i.roomInstanceId}/pull`, { method: 'POST', body: { PlayerId: t.id } }), full);
          })}
        </div>
      </div>
      <div>
        <label className="block">
          <span className="label mb-1 block">Or any other room</span>
          <input value={text} onChange={e => setText(e.target.value)} placeholder="Find a room by name" className="input" />
        </label>
        {query && (
          <div className="mt-2 rounded-md border border-ink-800">
            {!search.data && <div className="p-3 text-[13px] text-ink-400">{search.error ? `Couldn't search: ${search.error}` : 'Searching…'}</div>}
            {search.data?.rooms.length === 0 && <div className="p-3 text-[13px] text-ink-400">No room with that name.</div>}
            {search.data?.rooms.filter(r => !r.archived).map(r => option(
              `room-${r.id}`, r.name, r.ownerName ? `by ${r.ownerName}` : '',
              t => post(`/players/${t.id}/forcejoin`, { RoomId: r.id })))}
          </div>
        )}
      </div>
    </EachDialog>
  );
}

// Not crypto.randomUUID: that is missing when the panel is opened over http.
function newId(): string {
  const hex = Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
  return hex.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
}

function GiveDialog({ targets, ...rest }: DialogProps) {
  const [to, setTo] = useState(targets);
  const [gift, setGift] = useState<GiftDraft>(EMPTY_GIFT);
  const problem = giftProblem(gift);
  const pick = targets.length === 0;
  // Trying again sends the same id, so whoever got it already doesn't get it
  // twice. A different gift is a new one.
  const sending = useRef({ gift: '', id: '' });
  const send = (t: Target) => {
    const body = giftBody(gift);
    const key = JSON.stringify(body);
    if (sending.current.gift !== key) sending.current = { gift: key, id: newId() };
    return post(`/players/${t.id}/gift`, { ...body, RequestId: sending.current.id });
  };
  return (
    <EachDialog
      {...rest}
      targets={to}
      size="lg"
      title={pick ? 'Give an item' : `Give ${names(targets)} something`}
      action="Send to"
      done="Sent a gift to"
      ready={!problem && to.length > 0}
      run={send}
    >
      {pick && (
        <div>
          <div className="label mb-1">Who gets it</div>
          <PlayerPicker label="Add a player" exclude={to.map(t => t.id)} onPick={p => setTo(list => [...list, p])} autoFocus />
          {to.length > 0 && (
            <div className="mt-2 flex flex-wrap gap-1.5">
              {to.map(t => (
                <span key={t.id} className="inline-flex items-center gap-1 rounded bg-tint py-0.5 pl-2 pr-1 text-[13px] font-semibold text-tint-text">
                  {t.name}
                  <button type="button" aria-label={`Remove ${t.name}`} onClick={() => setTo(list => list.filter(x => x.id !== t.id))} className="rounded p-0.5 hover:bg-ink-950/40"><X className="size-3.5" /></button>
                </span>
              ))}
            </div>
          )}
        </div>
      )}
      <GiftFields value={gift} onChange={setGift} />
      <p className="text-[13px] text-ink-400">It arrives as a gift box in the game. They get what's inside when they open it.</p>
    </EachDialog>
  );
}

function PasswordDialog({ targets, onClose, onChanged }: DialogProps) {
  const toast = useToast();
  const [player, setPlayer] = useState<Target | null>(targets[0] ?? null);
  const [password, setPassword] = useState('');
  const [show, setShow] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const suggest = () => {
    // Easy to read out loud: no letters or digits that look alike.
    const letters = 'ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789';
    const random = crypto.getRandomValues(new Uint32Array(14));
    setPassword(Array.from(random, n => letters[n % letters.length]).join(''));
    setShow(true);
  };
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!player || password.length < 8) return;
    setBusy(true);
    setError(null);
    try {
      await post(`/players/${player.id}/password`, { NewPassword: password });
      toast.push(`New password set for ${player.name}.`, 'success');
      onChanged();
      onClose();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      title={player ? `Reset the password of ${player.name}` : 'Reset a password'}
      open
      onClose={onClose}
      busy={busy}
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="submit" form="reset-password" className="btn-primary" disabled={busy || !player || password.length < 8}>{busy ? 'Working…' : 'Set password'}</button>
      </>}
    >
      <form id="reset-password" onSubmit={save} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        {targets.length === 0 && (player ? (
          <p>For <b>{player.name}</b> (@{player.username}). <button type="button" className="link" onClick={() => setPlayer(null)}>Choose someone else</button></p>
        ) : (
          <PlayerPicker label="Whose password" onPick={setPlayer} autoFocus />
        ))}
        <div>
          <label className="label mb-1 block" htmlFor="new-password">New password</label>
          <div className="flex gap-2">
            <input id="new-password" type={show ? 'text' : 'password'} value={password} onChange={e => setPassword(e.target.value)} autoComplete="new-password" className="input flex-1 font-mono text-[13px]" />
            <button type="button" className="btn-secondary" onClick={() => setShow(s => !s)}>{show ? 'Hide' : 'Show'}</button>
            <button type="button" className="btn-secondary" onClick={suggest}>Suggest one</button>
          </div>
          <p className="mt-1.5 text-[13px] text-ink-400">At least 8 characters. Copy it now: it can't be looked up later.</p>
        </div>
        <p className="text-ink-200">They are signed out everywhere and need the new password to get back in.</p>
      </form>
    </Modal>
  );
}
