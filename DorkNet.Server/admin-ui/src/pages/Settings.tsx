import { useCallback, useEffect, useRef, useState } from 'react';
import { useLocation } from 'react-router';
import { get, post } from '../lib/api';
import { absoluteTime, relativeTime } from '../lib/format';
import {
  defaultCircuitLimits, defaultGameConfig,
  type BaseRooms, type CircuitLimits, type Doors, type GameConfig, type PlayMenuTags, type RewardOptions, type ServerSettings, type SignInSettings, type Weekly,
} from '../lib/settings';
import { Confirm } from '../components/Confirm';
import { PageHeader } from '../components/PageHeader';
import { LoadError, Loading } from '../components/Panel';
import { SwitchRow } from '../components/settings/Fields';
import { CircuitSettings, GameSettings } from '../components/settings/Game';
import { BaseRoomSettings, DoorSettings, PlayMenuSettings } from '../components/settings/PlayMenu';
import { SignInInfo } from '../components/settings/SignIn';
import { WeeklySettings } from '../components/settings/Weekly';
import { useToast } from '../components/Toast';
import { SplitTests } from './SplitTests';

interface Section<T> {
  title: string;
  value: T | null;
  error: string | null;
  changed: boolean;
  set: (next: T) => void;
  load: () => Promise<void>;
  save: () => Promise<void>;
  discard: () => void;
  reset?: () => Promise<void>;
}

// Edits nobody saved yet outlive a look at another page. `base` is what they
// were made on top of.
interface Edit<T> { draft: T; base: T }
const kept = new Map<string, unknown>();
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

// Puts the fields that were edited on top of what the server has now, so
// saving them doesn't undo what someone else changed meanwhile.
function onto<T>({ draft, base }: Edit<T>, now: T): Edit<T> | null {
  const next = put(draft, base, now);
  return same(next, now) ? null : { draft: next, base: now };
}

function put<T>(draft: T, base: T, now: T): T {
  const next = { ...now };
  for (const key of Object.keys(draft as object) as Array<keyof T>)
    if (!same(draft[key], base[key])) next[key] = draft[key];
  return next;
}

function useSection<T>(title: string, path: string, write: (next: T, saved: T) => Promise<T>, reset?: (saved: T) => Promise<T>): Section<T> {
  const [saved, setSaved] = useState<T | null>(null);
  const [edit, setEditState] = useState<Edit<T> | null>(() => (kept.get(path) as Edit<T> | undefined) ?? null);
  const [error, setError] = useState<string | null>(null);
  const setEdit = useCallback((change: (now: Edit<T> | null) => Edit<T> | null) => {
    setEditState(now => {
      const value = change(now);
      if (value === null) kept.delete(path); else kept.set(path, value);
      return value;
    });
  }, [path]);
  // Counts reads and writes, so an answer older than the last one is dropped.
  const turn = useRef(0);
  // `sent` is what a save that failed tried to write.
  const read = useCallback(async (sent?: T) => {
    const mine = ++turn.current;
    try {
      const now = await get<T>(path);
      if (mine !== turn.current) return;
      setSaved(now);
      setEdit(e => {
        if (!e) return e;
        if (sent === undefined) return onto(e, now);
        // First what the save tried, then what was typed during it: undoing
        // a change that did get through is a change of its own.
        const next = put(e.draft, sent, put(sent, e.base, now));
        return same(next, now) ? null : { draft: next, base: now };
      });
      setError(null);
    } catch (e) { if (mine === turn.current) setError((e as Error).message); }
  }, [path, setEdit]);
  const load = useCallback(() => read(), [read]);
  useEffect(() => { void load(); }, [load]);
  const draft = edit?.draft ?? null;
  const changed = draft !== null && saved !== null && !same(draft, saved);
  return {
    title, error, changed, load,
    value: saved === null ? null : draft ?? saved,
    set: next => { if (saved !== null) setEdit(() => ({ draft: next, base: saved })); },
    discard: () => setEdit(() => null),
    save: async () => {
      if (!changed) return;
      const sent = draft;
      try {
        const now = await write(sent, saved);
        turn.current++;
        setSaved(now);
        // Keep what was typed while it was saving.
        setEdit(e => e && (e.draft === sent ? null : onto({ draft: e.draft, base: sent }, now)));
      } catch (e) {
        // Part of it may have been saved: show what the server has now.
        await read(sent);
        throw e;
      }
    },
    reset: reset && (async () => {
      if (!saved) return;
      const now = await reset(saved);
      turn.current++;
      setSaved(now);
      setEdit(() => null);
    }),
  };
}

const TOGGLES = [
  ['signupsDisabled', '/settings/signups', 'Disabled'],
  ['globalFriendsEnabled', '/settings/global-friends', 'Enabled'],
  ['allAvatarItemsOwned', '/settings/all-avatar-items', 'Enabled'],
  ['roomBlobVersionClampDisabled', '/settings/room-blob-version-clamp', 'Disabled'],
  ['profanityFilterDisabled', '/settings/profanity', 'Disabled'],
  ['youTubeDisabled', '/settings/youtube', 'Disabled'],
] as const;

export function Settings() {
  const toast = useToast();
  const server = useSection<ServerSettings>('Server', '/settings', async (next, saved) => {
    let now = saved;
    for (const [key, path, field] of TOGGLES)
      if (next[key] !== saved[key]) now = await post<ServerSettings>(path, { [field]: next[key] });
    return now;
  });
  // Read only, so there is never anything to write.
  const signIn = useSection<SignInSettings>('Sign-in', '/settings/sign-in', async v => v);
  const tags = useSection<PlayMenuTags>('Play menu tags', '/settings/play-menu-tags',
    v => post('/settings/play-menu-tags', { PinnedTags: v.pinnedTags, PopularTags: v.popularTags, TrendingTags: v.trendingTags }),
    () => post('/settings/play-menu-tags', { PinnedTags: [], PopularTags: [], TrendingTags: [] }));
  const doors = useSection<Doors>('Rec Center doors', '/settings/rec-center-doors',
    v => post('/settings/rec-center-doors', { Doors: v.doors }),
    () => post('/settings/rec-center-doors', { Doors: [] }));
  const base = useSection<BaseRooms>('Base rooms', '/settings/base-rooms',
    async v => ({ ...v, names: (await post<{ names: string[] }>('/settings/base-rooms', { Names: v.names })).names }),
    async v => ({ ...v, names: (await post<{ names: string[] }>('/settings/base-rooms', { Names: [] })).names }));
  const weekly = useSection<Weekly>('Weekly challenges', '/settings/weekly-challenges',
    v => post('/settings/weekly-challenges', { Challenges: v.automatic ? [] : v.challenges, Reward: v.reward }),
    () => post('/settings/weekly-challenges', { Challenges: [] }));
  const game = useSection<GameConfig>('Game settings', '/settings/gameconfigs',
    v => post('/settings/gameconfigs', v), () => post('/settings/gameconfigs', defaultGameConfig()));
  const circuits = useSection<CircuitLimits>('Circuit limits', '/settings/circuits-limits',
    v => post('/settings/circuits-limits', v), () => post('/settings/circuits-limits', defaultCircuitLimits()));
  const [options, setOptions] = useState<RewardOptions | null>(null);
  useEffect(() => { get<RewardOptions>('/settings/weekly-challenges/reward-options').then(setOptions).catch(() => { /* the item already set still shows */ }); }, []);

  const sections = [
    { id: 'server', s: server, blurb: 'These apply right away, for everyone.', body: server.value && <ServerToggles value={server.value} onChange={server.set} /> },
    { id: 'sign-in', s: signIn, blurb: 'Signing in to the website and this panel with another service (OAuth). The game keeps its own sign-in.', body: signIn.value && <SignInInfo value={signIn.value} /> },
    { id: 'play-menu', s: tags, blurb: 'The filters in the Play menu on the watch.', body: tags.value && <PlayMenuSettings value={tags.value} onChange={tags.set} /> },
    { id: 'doors', s: doors, blurb: 'What each door in the Rec Center is called and which rooms are behind it.', body: doors.value && <DoorSettings value={doors.value} onChange={doors.set} /> },
    { id: 'base-rooms', s: base, blurb: 'What players can start from when they make a room, in this order. MakerRoom is the empty one.', body: base.value && <BaseRoomSettings value={base.value} onChange={base.set} /> },
    { id: 'weekly', s: weekly, blurb: 'Shown on the watch. Three finished ones earn the reward; every Sunday starts from zero.', body: weekly.value && <WeeklySettings value={weekly.value} onChange={weekly.set} options={options} /> },
    { id: 'game', s: game, blurb: 'Read by the game when it starts.', body: game.value && <GameSettings value={game.value} onChange={game.set} /> },
    { id: 'circuits', s: circuits, blurb: 'Far above what Rec Room allowed. Players have to join their room again to get a change.', body: circuits.value && <CircuitSettings value={circuits.value} onChange={circuits.set} /> },
  ];
  const all: Array<Section<never>> = [server, signIn, tags, doors, base, weekly, game, circuits] as never;
  const changed = all.filter(s => s.changed);
  const [saving, setSaving] = useState(false);
  const [problems, setProblems] = useState<string[]>([]);
  const [resetting, setResetting] = useState<number | null>(null);

  const save = async () => {
    setSaving(true);
    const failed: string[] = [];
    // One after the other: they all write the same settings row.
    for (const s of changed) {
      try { await s.save(); }
      catch (e) { failed.push(`${s.title}: ${(e as Error).message}`); }
    }
    setProblems(failed);
    setSaving(false);
    if (failed.length === 0) toast.push('Settings saved.', 'success');
  };
  const dirty = changed.length > 0;
  useEffect(() => { if (!dirty) setProblems([]); }, [dirty]);
  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  // A link to a section waits for the ones above it, which push it down.
  const { hash, key } = useLocation();
  const ready = all.every(s => s.value || s.error);
  const jumped = useRef<string | null>(null);
  useEffect(() => {
    if (!ready || !hash || jumped.current === key) return;
    jumped.current = key;
    document.getElementById(hash.slice(1))?.scrollIntoView({ block: 'start' });
  }, [ready, hash, key]);

  const target = resetting === null ? null : sections[resetting];
  return (
    <div>
      <PageHeader title="Settings" />
      <div className="grid items-start gap-5 xl:grid-cols-[180px_minmax(0,1fr)]">
        <nav aria-label="Settings sections" className="hidden xl:sticky xl:top-[72px] xl:block">
          <ul>
            {sections.map(({ id, s }) => (
              <li key={id}><a href={`#${id}`} className="flex items-center justify-between rounded-md px-2.5 py-1.5 hover:bg-ink-850" onClick={e => { e.preventDefault(); document.getElementById(id)?.scrollIntoView({ block: 'start' }); }}>{s.title}{s.changed && <span className="size-2 rounded-full bg-brand-500"><span className="sr-only">changed</span></span>}</a></li>
            ))}
            <li><a href="#split-tests" className="flex rounded-md px-2.5 py-1.5 hover:bg-ink-850" onClick={e => { e.preventDefault(); document.getElementById('split-tests')?.scrollIntoView({ block: 'start' }); }}>A/B tests</a></li>
          </ul>
        </nav>
        <div className="grid max-w-[880px] gap-3.5">
          {sections.map(({ id, s, blurb, body }, i) => {
            const at = (s.value as { updatedAt?: string } | null)?.updatedAt;
            return (
              <section key={id} id={id} aria-label={s.title} className="card scroll-mt-[72px] px-4 py-3.5 sm:px-[18px]">
                <div className="mb-3 flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
                  <div className="min-w-0">
                    <h2>{s.title}</h2>
                    <p className="text-[13px] text-ink-400">{blurb}{at && new Date(at).getFullYear() > 2000 && <span title={absoluteTime(at)}> Last changed {relativeTime(at)}.</span>}</p>
                  </div>
                  {s.reset && s.value && <button type="button" className="btn-secondary btn-sm" disabled={saving} onClick={() => setResetting(i)}>Back to defaults…</button>}
                </div>
                {s.error && <LoadError what={s.title.toLowerCase()} error={s.error} onRetry={s.load} className="mb-3" />}
                {!s.value && !s.error && <Loading what={s.title.toLowerCase()} />}
                {body}
              </section>
            );
          })}
          <SplitTests />
        </div>
      </div>
      {dirty && (
        <div className="sticky bottom-3 z-20 mt-4 rounded-lg border border-ink-700 bg-ink-950 px-4 py-3 shadow-float xl:ml-[200px] xl:max-w-[880px]" role="region" aria-label="Unsaved changes">
          {problems.length > 0 && <ul role="alert" className="mb-2 text-danger">{problems.map(p => <li key={p}>{p}</li>)}</ul>}
          <div className="flex flex-wrap items-center gap-2">
            <span className="min-w-0 flex-1 basis-48"><b>Not saved yet:</b> {changed.map(s => s.title).join(', ')}</span>
            <button type="button" className="btn-secondary" disabled={saving} onClick={() => changed.forEach(s => s.discard())}>Undo changes</button>
            <button type="button" className="btn-primary" disabled={saving} onClick={save}>{saving ? 'Saving…' : 'Save'}</button>
          </div>
        </div>
      )}
      <Confirm
        open={!!target}
        onClose={() => setResetting(null)}
        title={`${target?.s.title}: back to defaults`}
        body="This replaces what is set now, right away."
        confirmLabel="Use the defaults"
        destructive
        onConfirm={async () => {
          try { await target!.s.reset!(); toast.push(`${target!.s.title}: defaults are back.`, 'success'); }
          catch (e) { toast.push(`${target!.s.title}: ${(e as Error).message}`, 'error'); }
        }}
      />
    </div>
  );
}

function ServerToggles({ value: v, onChange }: { value: ServerSettings; onChange: (next: ServerSettings) => void }) {
  return (
    <div className="divide-y divide-ink-800">
      <SwitchRow title="Allow new accounts" hint="When off, nobody can make an account from the game. Existing players keep theirs." checked={!v.signupsDisabled} onChange={on => onChange({ ...v, signupsDisabled: !on })} />
      <SwitchRow title="Everyone is friends" hint="Every player sees everyone else as a friend. Blocks still count, and turning it off brings the real lists back." checked={v.globalFriendsEnabled} onChange={on => onChange({ ...v, globalFriendsEnabled: on })} />
      <SwitchRow title="Everyone owns every avatar item" hint="The whole wardrobe and every hair dye. What players really own stays as it is." checked={v.allAvatarItemsOwned} onChange={on => onChange({ ...v, allAvatarItemsOwned: on })} />
      <SwitchRow title="Profanity filter" hint="Covers room names, invention names and chat." checked={!v.profanityFilterDisabled} onChange={on => onChange({ ...v, profanityFilterDisabled: !on })} />
      <SwitchRow title="Open rooms saved by newer clients" hint="When off, imported rooms can refuse to open with “update Rec Room to visit this room”." checked={!v.roomBlobVersionClampDisabled} onChange={on => onChange({ ...v, roomBlobVersionClampDisabled: !on })} />
      <SwitchRow title="YouTube on video players" hint="Room owners can play YouTube videos on Remote Video Players, with or without Plex. Each player's PC loads them from YouTube. When you turn it off, what is on plays to its end." checked={!v.youTubeDisabled} onChange={on => onChange({ ...v, youTubeDisabled: !on })} />
    </div>
  );
}
