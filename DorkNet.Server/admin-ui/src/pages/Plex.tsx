import { useEffect, useId, useRef, useState } from 'react';
import { Link } from 'react-router';
import { ApiError, errorCode } from '../lib/api';
import { announceChange } from '../lib/changes';
import { clock } from '../lib/format';
import {
  checkSignIn, chooseServer, PLEX_WAIT, recordAs, shareLibraries, signOut, startSignIn,
  type PlexLibraries, type PlexLibrary, type PlexServer, type PlexSignIn, type PlexStatus, type PlexUser,
} from '../lib/plex';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { LoadError, Loading, Panel } from '../components/Panel';
import { Status } from '../components/Status';
import { useToast } from '../components/Toast';

export function Plex() {
  const toast = useToast();
  const { data, error, refresh } = useLive<PlexStatus>('/plex', 60_000, PLEX_WAIT);
  const [leaving, setLeaving] = useState(false);
  const reload = async () => { await refresh(); announceChange(); };
  // A new sign-in can change every list, also when the server stays the same.
  const [round, setRound] = useState(0);
  const signedIn = async () => { await reload(); setRound(n => n + 1); };
  const leave = async () => {
    try { await signOut(); toast.push('Signed out of Plex.', 'success'); }
    catch (e) { toast.push(`Couldn't sign out. ${(e as Error).message}`, 'error'); }
    await reload();
  };
  return (
    <div className="max-w-3xl">
      <PageHeader
        title="Plex"
        blurb="Movies and shows from your Plex server, for the video players in the game. Players pick a title on their watch and it plays in the room."
      />
      {error && <LoadError what="the Plex connection" error={error} onRetry={refresh} className="mb-3.5" />}
      {!data && !error && <div className="card"><Loading what="the Plex connection" /></div>}
      {data && (
        <div className="space-y-3.5">
          {data.source === 'none' && (
            <Panel title="Connect Plex">
              <p className="mb-3 max-w-[65ch] text-ink-300">Sign in with the account that owns the Plex server, or one it is shared with. You type your password on Plex's own page, never here.</p>
              <SignIn label="Sign in with Plex" onDone={signedIn} />
            </Panel>
          )}
          {data.source === 'environment' && (
            <Panel title="Connection">
              <Facts rows={[['Signed in through', "The server's own settings"], ['Server', <Health of={data.server} />]]} />
              <Trouble of={[data.server]} onRetry={refresh} />
              <p className="mb-3 mt-3 max-w-[65ch] text-ink-300">
                Plex was set up in the server's environment, so there is nothing to pick here. Sign in to choose
                the server, the libraries and who gets the watch history on this page. That replaces the old settings.
              </p>
              <SignIn label="Sign in with Plex" onDone={signedIn} />
            </Panel>
          )}
          {data.source === 'account' && <>
            <Panel title="Connection" aside={<button type="button" className="btn-warn btn-sm" onClick={() => setLeaving(true)}>Sign out…</button>}>
              <Facts rows={[
                ['Plex account', data.account?.name ?? 'Unknown'],
                ['Server', data.server ? <Health of={data.server} /> : <Status kind="warn">Pick one below</Status>],
                ['Records watching as', data.watcher ? <Health of={data.watcher} /> : 'Nobody'],
              ]} />
              <Trouble of={[data.server, data.watcher]} onRetry={refresh} />
            </Panel>
            <Servers key={round} current={data.server?.id ?? null} onChange={reload} onSignedIn={signedIn} />
            {data.server && <>
              <Libraries key={`l${round}-${data.server.id}`} onChange={reload} />
              <Watcher key={`w${round}-${data.server.id}`} current={data.watcher} onChange={reload} onSignedIn={signedIn} />
            </>}
          </>}
          {data.source !== 'none' && (
            <p className="px-1 text-[13px] text-ink-400">
              Admins can always use Plex in the game. To let someone else, open them
              in <Link to="/players" className="link">Players</Link> and choose “Role and access”.
            </p>
          )}
          <p className="px-1 text-[13px] text-ink-400">
            YouTube on video players works without Plex. Its switch is
            in <Link to="/settings#server" className="link">Settings</Link>.
          </p>
        </div>
      )}
      <Confirm
        title="Sign out of Plex?"
        body="Plex stops for everyone in the game, unless this server also has Plex set in its environment. The server, libraries and user picked here are forgotten."
        confirmLabel="Sign out"
        destructive
        open={leaving}
        onClose={() => setLeaving(false)}
        onConfirm={leave}
      />
    </div>
  );
}

function Facts({ rows }: { rows: Array<[string, React.ReactNode]> }) {
  return (
    <dl className="divide-y divide-ink-800">
      {rows.map(([label, value]) => (
        <div key={label} className="flex justify-between gap-4 py-[7px]">
          <dt className="shrink-0 text-ink-400">{label}</dt>
          <dd className="min-w-0 text-right font-medium">{value}</dd>
        </div>
      ))}
    </dl>
  );
}

function Health({ of }: { of: { name: string; error: string | null } | null }) {
  if (!of) return <Status kind="bad">Not found</Status>;
  return <span className="inline-flex flex-wrap items-center justify-end gap-x-2.5">{of.name} <Status kind={of.error ? 'warn' : 'ok'}>{of.error ? 'Needs attention' : 'Working'}</Status></span>;
}

// What is wrong, in the server's words.
function Trouble({ of, onRetry }: { of: Array<{ name: string; error: string | null } | null>; onRetry: () => void }) {
  const wrong = of.filter(k => k?.error);
  if (wrong.length === 0) return null;
  return (
    <div className="mt-2 space-y-1.5">
      {wrong.map((k, i) => <p key={i} role="alert" className="max-w-[65ch] text-[13.5px] text-warn"><b>{k!.name}:</b> {k!.error}</p>)}
      <button type="button" className="btn-secondary btn-sm" onClick={onRetry}>Check again</button>
    </div>
  );
}

function Alert({ children, id }: { children: React.ReactNode; id?: string }) {
  return <p id={id} role="alert" className="text-[13.5px] text-danger">{children}</p>;
}

const CHECK_EVERY = 2000;
// Plex turns away anyone who asks more often.
const CHECK_GAP = 1000;

// Plex signs people in on its own page. This opens that page in a new tab
// and asks the server until Plex says it's done.
function SignIn({ label, onDone }: { label: string; onDone: () => Promise<void> }) {
  const toast = useToast();
  const [opening, setOpening] = useState(false);
  const [attempt, setAttempt] = useState<(PlexSignIn & { opened: boolean }) | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [unsure, setUnsure] = useState(false);
  const done = useRef(onDone);
  done.current = async () => { await onDone(); toast.push('Signed in with Plex.', 'success'); };
  // Off once the page is left, so a late answer opens nothing.
  const here = useRef(true);
  useEffect(() => { here.current = true; return () => { here.current = false; }; }, []);

  const start = async () => {
    // Opened by the press itself: a browser blocks tabs opened later.
    const tab = window.open('', '_blank');
    if (tab) tab.opener = null;
    setOpening(true);
    setError(null);
    setUnsure(false);
    try {
      const next = await startSignIn();
      if (!next.url.startsWith('https://')) throw new Error("The server didn't answer with a Plex address.");
      if (!here.current) { tab?.close(); return; }
      if (tab && !tab.closed) tab.location.href = next.url;
      setAttempt({ ...next, opened: !!tab });
    } catch (e) {
      tab?.close();
      setError((e as Error).message);
    } finally {
      setOpening(false);
    }
  };

  const id = attempt?.id;
  const expiresAt = attempt?.expiresAt;
  useEffect(() => {
    if (!id || !expiresAt) return;
    let over = false;
    let asking = false;
    let timer = 0;
    let asked = performance.now();
    const stop = (why: string | null) => { over = true; setAttempt(null); setError(why); };
    const ask = async () => {
      if (over || asking) return;
      window.clearTimeout(timer);
      asking = true;
      try {
        const { state } = await checkSignIn(id);
        if (over) return;
        setUnsure(false);
        if (state === 'done') {
          over = true;
          await done.current();
          if (here.current) setAttempt(null);
          return;
        }
        if (state === 'expired') return stop('That sign-in ran out of time. Start again.');
      } catch (e) {
        if (over) return;
        // A refusal won't change; a hiccup will.
        if (e instanceof ApiError && e.status >= 400 && e.status < 500) return stop(e.message);
        if (Date.now() > Date.parse(expiresAt)) return stop('That sign-in ran out of time. Start again.');
        setUnsure(true);
      } finally {
        asking = false;
        asked = performance.now();
      }
      timer = window.setTimeout(ask, CHECK_EVERY);
    };
    // Browsers slow down the clock of a tab in the background, which this one
    // is while someone signs in, so ask as soon as they're back.
    const back = () => { if (!document.hidden && performance.now() - asked >= CHECK_GAP) void ask(); };
    document.addEventListener('visibilitychange', back);
    timer = window.setTimeout(ask, CHECK_EVERY);
    return () => { over = true; window.clearTimeout(timer); document.removeEventListener('visibilitychange', back); };
  }, [id, expiresAt]);

  if (attempt) {
    return (
      <div>
        <p role="status"><Status kind="warn">Waiting for Plex</Status></p>
        <p className="mb-3 mt-1.5 max-w-[65ch] text-ink-300">
          {attempt.opened ? 'Sign in on the Plex page that opened in a new tab, then come back here.' : 'Your browser blocked the new tab. Open the Plex page yourself, sign in there, then come back here.'}{' '}
          Keep this page open. The sign-in works until {clock(new Date(attempt.expiresAt))}.
        </p>
        {unsure && <p className="mb-3 text-[13.5px] text-warn">Couldn't ask if you're signed in yet. Still trying.</p>}
        <div className="flex flex-wrap gap-2">
          <a href={attempt.url} target="_blank" rel="noopener noreferrer" className={attempt.opened ? 'btn-secondary' : 'btn-primary'}>{attempt.opened ? 'Open the page again' : 'Open the Plex page'}</a>
          <button type="button" className="btn-ghost" onClick={() => { setAttempt(null); setUnsure(false); }}>Cancel</button>
        </div>
      </div>
    );
  }
  return (
    <div className="space-y-2">
      <button type="button" className="btn-primary" onClick={start} disabled={opening}>{opening ? 'Opening Plex…' : label}</button>
      {error && <Alert>{error}</Alert>}
    </div>
  );
}

// Runs one change and keeps what went wrong next to it.
function useChange(onChange: () => Promise<void>) {
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ code: string | null; message: string } | null>(null);
  const run = async (fn: () => Promise<unknown>, done: string): Promise<boolean> => {
    setBusy(true);
    setError(null);
    let ok = false;
    try {
      await fn();
      ok = true;
      toast.push(done, 'success');
    } catch (e) {
      setError({ code: errorCode(e), message: (e as Error).message });
      // The form this came from is about to start over.
      if (errorCode(e) === 'server-changed') toast.push((e as Error).message, 'error');
    }
    // Even after an error: one that took too long may have worked.
    await onChange();
    setBusy(false);
    return ok;
  };
  return { busy, error, clear: () => setError(null), run };
}

function Choice({ name, checked, onPick, title, hint, disabled }: {
  name: string; checked: boolean; onPick: () => void; title: string; hint?: string; disabled?: boolean;
}) {
  return (
    <label className="flex items-start gap-2.5 py-1.5">
      <input type="radio" name={name} className="mt-0.5" checked={checked} onChange={onPick} disabled={disabled} />
      <span className="min-w-0"><span className="font-medium">{title}</span>{hint && <span className="block text-[13px] text-ink-400">{hint}</span>}</span>
    </label>
  );
}

const SIGNED_OUT = 'not-signed-in';

// Plex dropped the account, for example because its password was changed.
function SignInAgain({ why, onDone }: { why: string; onDone: () => Promise<void> }) {
  return (
    <div className="space-y-3">
      <Alert>{why}</Alert>
      <SignIn label="Sign in again" onDone={onDone} />
    </div>
  );
}

function Servers({ current, onChange, onSignedIn }: { current: string | null; onChange: () => Promise<void>; onSignedIn: () => Promise<void> }) {
  const name = useId();
  const { data, error, code, refresh } = useLive<PlexServer[]>('/plex/servers', 0, PLEX_WAIT);
  const { busy, error: failed, clear, run } = useChange(onChange);
  const [pick, setPick] = useState<string | null>(null);
  const chosen = pick ?? current;
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    const server = data?.find(s => s.id === chosen);
    if (server && await run(() => chooseServer(server.id), `Players watch from ${server.name} now.`)) setPick(null);
  };
  return (
    <Panel title={current ? 'Server' : 'Pick a server'} aside="Where the movies and shows come from">
      {error && (code === SIGNED_OUT ? <SignInAgain why={error} onDone={onSignedIn} /> : <LoadError what="your servers" error={error} onRetry={refresh} />)}
      {!data && !error && <Loading what="your servers" />}
      {data?.length === 0 && <Empty title="No servers on this account" blurb="Sign out and use the account that owns the server, or have the server shared with this one." />}
      {data && data.length > 0 && (
        <form onSubmit={save}>
          <fieldset disabled={busy}>
            <legend className="sr-only">Plex server</legend>
            {data.map(s => <Choice key={s.id} name={name} title={s.name} hint={s.owned ? undefined : 'Shared with this account'} checked={chosen === s.id} onPick={() => { setPick(s.id); clear(); }} />)}
          </fieldset>
          {failed && (failed.code === SIGNED_OUT ? null : <Alert>{failed.message}</Alert>)}
          {current && chosen !== current && <p role="status" className="mt-1 max-w-[65ch] text-[13.5px] text-warn">Another server starts over: players see all its libraries, and nobody's watching is recorded, until you pick again.</p>}
          {(chosen !== current || failed) && chosen && (
            <div className="mt-2 flex flex-wrap items-center gap-3">
              <button type="submit" className="btn-primary" disabled={busy}>{busy ? 'Connecting…' : 'Use this server'}</button>
              {busy && <span role="status" className="text-[13px] text-ink-400">Looking for the best way to reach it. This can take 15 seconds.</span>}
            </div>
          )}
        </form>
      )}
      {failed?.code === SIGNED_OUT && <SignInAgain why={failed.message} onDone={onSignedIn} />}
    </Panel>
  );
}

// Says what is inside, unless the name already does.
function kindOf(l: PlexLibrary) {
  const kind = l.type === 'movie' ? 'Movies' : 'Shows';
  return l.title.toLowerCase().includes(kind.toLowerCase()) ? null : <span className="text-[13px] text-ink-400"> {kind}</span>;
}

function Libraries({ onChange }: { onChange: () => Promise<void> }) {
  const name = useId();
  const { data, error, refresh } = useLive<PlexLibraries>('/plex/libraries', 0, PLEX_WAIT);
  const { busy, error: failed, clear, run } = useChange(async () => { await Promise.all([refresh(), onChange()]); });
  // Belongs to one server: the same ids are other libraries on the next.
  const [edit, setDraft] = useState<{ server: string; all: boolean; ids: string[] } | null>(null);
  const draft = edit && edit.server === data?.server ? edit : null;
  const saved = data && { all: data.all, ids: data.items.filter(l => l.shared).map(l => l.id) };
  const now = draft ?? saved;
  const changed = !!draft && !!saved && (draft.all !== saved.all || (!draft.all && [...draft.ids].sort().join() !== [...saved.ids].sort().join()));
  const none = !!now && !now.all && now.ids.length === 0;
  const change = (next: { all: boolean; ids: string[] }) => { if (data) setDraft({ ...next, server: data.server }); clear(); };
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (data && now && !none && await run(() => shareLibraries(data.server, now.all ? null : now.ids), 'Libraries saved.')) setDraft(null);
  };
  return (
    <Panel title="Libraries" aside="What players can browse">
      {error && <LoadError what="the libraries" error={error} onRetry={refresh} />}
      {!data && !error && <Loading what="the libraries" />}
      {data?.items.length === 0 && <Empty title="No movie or show libraries" blurb="Make one in Plex, or pick another server." />}
      {data && now && data.items.length > 0 && (
        <form onSubmit={save}>
          <fieldset disabled={busy}>
            <legend className="sr-only">Libraries players see</legend>
            <Choice name={name} title="All of them" hint="Also ones you add to Plex later." checked={now.all} onPick={() => change({ ...now, all: true })} />
            <Choice name={name} title="Only the ones I pick" checked={!now.all} onPick={() => change({ ...now, all: false })} />
            {!now.all && (
              <div className="ml-6">
                {data.items.map(l => (
                  <label key={l.id} className="flex items-center gap-2.5 py-1.5">
                    <input type="checkbox" checked={now.ids.includes(l.id)} onChange={e => change({ all: false, ids: e.target.checked ? [...now.ids, l.id] : now.ids.filter(id => id !== l.id) })} />
                    <span className="min-w-0">{l.title}{kindOf(l)}</span>
                  </label>
                ))}
              </div>
            )}
          </fieldset>
          {none && <p role="status" className="mt-1 text-[13.5px] text-warn">Pick at least one. To turn Plex off, sign out.</p>}
          {failed && <Alert>{failed.message}</Alert>}
          {changed && (
            <div className="mt-2 flex flex-wrap gap-2">
              <button type="submit" className="btn-primary" disabled={busy || none}>{busy ? 'Saving…' : 'Save libraries'}</button>
              <button type="button" className="btn-secondary" disabled={busy} onClick={() => { setDraft(null); clear(); }}>Undo</button>
            </div>
          )}
        </form>
      )}
    </Panel>
  );
}

const NOBODY = '';

function Watcher({ current, onChange, onSignedIn }: { current: PlexStatus['watcher']; onChange: () => Promise<void>; onSignedIn: () => Promise<void> }) {
  const name = useId();
  const pinError = useId();
  const field = useRef<HTMLInputElement>(null);
  const { data, error, refresh } = useLive<PlexUser[]>('/plex/users', 0, PLEX_WAIT);
  const { busy, error: failed, clear, run } = useChange(onChange);
  const [pick, setPick] = useState<string | null>(null);
  // Lives only while it is typed, and is cleared by every try.
  const [pin, setPin] = useState('');
  // Set when Plex asks for one the list didn't mention.
  const [asked, setAsked] = useState<string | null>(null);
  const saved = current?.id ?? NOBODY;
  const chosen = pick ?? saved;
  const user = data?.find(u => u.id === chosen);
  // The same user again is worth a try when Plex stopped accepting them.
  const canSave = chosen !== saved || !!current?.error || !!failed;
  const needsPin = canSave && !!user && (user.hasPin || asked === user.id);
  const aboutPin = failed?.code === 'pin-wrong' || failed?.code === 'pin-required';
  const choose = (id: string) => { setPick(id); setPin(''); clear(); };
  useEffect(() => { if (aboutPin && !busy) field.current?.focus(); }, [aboutPin, busy, failed]);

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    const typed = needsPin ? pin : null;
    setPin('');
    const ok = await run(async () => {
      try {
        await recordAs(user?.id ?? null, typed);
      } catch (err) {
        if (user && errorCode(err) === 'pin-required') setAsked(user.id);
        throw err;
      }
    }, user ? `Watching is recorded as ${user.name} now.` : 'Watching is no longer recorded.');
    if (ok) { setPick(null); setAsked(null); }
  };
  return (
    <Panel title="Record watching as">
      <p className="mb-2 max-w-[65ch] text-ink-300">
        Whatever any room plays shows up in this person's Plex history and Continue Watching, also when they weren't there.
      </p>
      {error && <LoadError what="the Plex users" error={error} onRetry={refresh} />}
      {!data && !error && <Loading what="the Plex users" />}
      {data && (
        <form onSubmit={save} autoComplete="off">
          <fieldset disabled={busy}>
            <legend className="sr-only">Plex user</legend>
            <Choice name={name} title="Nobody" hint="Nothing is recorded in Plex." checked={chosen === NOBODY} onPick={() => choose(NOBODY)} />
            {data.map(u => (
              <div key={u.id}>
                <Choice name={name} title={u.name} hint={u.hasPin ? 'Has a PIN' : undefined} checked={chosen === u.id} onPick={() => choose(u.id)} />
                {needsPin && chosen === u.id && (
                  <label className="mb-2 ml-6 mt-1 block">
                    <span className="label mb-1 block">{u.name}'s Plex PIN</span>
                    <input
                      ref={field}
                      type="password"
                      inputMode="numeric"
                      autoComplete="one-time-code"
                      maxLength={4}
                      className="input !w-28"
                      value={pin}
                      onChange={e => setPin(e.target.value.replace(/\D/g, ''))}
                      aria-invalid={aboutPin}
                      aria-describedby={aboutPin ? pinError : undefined}
                    />
                    {aboutPin && !busy && <span className="mt-1 block"><Alert id={pinError}>{failed!.message}</Alert></span>}
                    <span className="mt-1 block text-[13px] text-ink-400">Four digits. Used once to ask Plex, and not saved.</span>
                  </label>
                )}
              </div>
            ))}
          </fieldset>
          {failed && failed.code !== SIGNED_OUT && !(aboutPin && needsPin) && <Alert>{failed.message}</Alert>}
          {canSave && (
            <div className="mt-2.5 flex flex-wrap gap-2">
              <button type="submit" className="btn-primary" disabled={busy || (needsPin && pin.length !== 4) || (!user && chosen !== NOBODY)}>
                {busy ? 'Asking Plex…' : user ? `Record as ${user.name}` : 'Record nothing'}
              </button>
              {chosen !== saved && <button type="button" className="btn-secondary" disabled={busy} onClick={() => { setPick(null); setPin(''); clear(); }}>Undo</button>}
            </div>
          )}
        </form>
      )}
      {failed?.code === SIGNED_OUT && <SignInAgain why={failed.message} onDone={onSignedIn} />}
    </Panel>
  );
}
