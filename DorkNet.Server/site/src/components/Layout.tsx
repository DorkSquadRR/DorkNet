import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate, useNavigationType, useSearchParams } from 'react-router';
import { errorCopy, getMe, signInUrl, signOut, SIGNIN_ERRORS, type AccountMe } from '../lib/account';
import { getDownloads, SignInRequiredError } from '../lib/downloads';
import { useTheme } from '../lib/theme';
import { useDialog } from '../lib/useDialog';
import { Menu, Moon, Search, Sun } from './Icons';
import { Brand, Navigation } from './Navigation';
import { PlayerAvatar } from './PlayerAvatar';

// The page's frame, in the admin panel's look: one dark bar along the top
// with the menu (a drawer on a phone), the search and your account.
export function Layout({ children }: { children: React.ReactNode }) {
  const location = useLocation();
  const how = useNavigationType();
  const [menuOpen, setMenuOpen] = useState(false);
  const closeMenu = useCallback(() => setMenuOpen(false), []);
  const menu = useDialog(menuOpen, closeMenu);
  const [theme, toggleTheme] = useTheme();
  const [hasDownloads, setHasDownloads] = useState(false);
  const [me, setMe] = useState<AccountMe | null>(null);
  const [signOutError, setSignOutError] = useState<string | null>(null);
  const [params, setParams] = useSearchParams();
  const signinError = params.get('signin_error');

  useEffect(() => {
    getDownloads().then((m) => setHasDownloads(m !== null))
      .catch((e) => setHasDownloads(e instanceof SignInRequiredError));
    getMe().then(setMe).catch(() => { /* site works without sign-in */ });
  }, []);
  useEffect(() => { setMenuOpen(false); }, [location.key]);
  // A new page starts at its top; going back returns to where you were.
  useEffect(() => { if (how !== 'POP') window.scrollTo(0, 0); }, [location.pathname]); // eslint-disable-line react-hooks/exhaustive-deps

  const doSignOut = async () => {
    setSignOutError(null);
    try {
      await signOut();
      window.location.assign('/');
    } catch (e) {
      setSignOutError((e as Error).message);
    }
  };

  return (
    <div className="flex min-h-screen flex-col">
      <a href="#main" className="sr-only z-50 rounded-md bg-ink-950 px-3 py-2 focus:not-sr-only focus:fixed focus:left-2 focus:top-2">Skip to the page</a>
      {menuOpen && (
        <div className="fixed inset-0 z-40 bg-[rgb(25_20_50/0.55)] lg:hidden" onMouseDown={e => { if (e.target === e.currentTarget) closeMenu(); }}>
          <div ref={menu} role="dialog" aria-modal="true" aria-label="Menu" tabIndex={-1} className="h-full w-[260px] max-w-[85vw] overflow-y-auto bg-side px-2.5 pb-6 pt-4 outline-none"><div className="px-2.5 pb-3"><Brand /></div><Navigation stacked hasDownloads={hasDownloads} /></div>
        </div>
      )}

      <header className="sticky top-0 z-30 shrink-0 bg-side text-side-text">
        <div className="mx-auto flex h-14 w-full max-w-[1600px] items-center gap-2 px-3 sm:gap-3.5 sm:px-6">
          <button type="button" onClick={() => setMenuOpen(true)} className="rounded-md p-2 hover:bg-white/5 focus-visible:outline-white lg:hidden" aria-label="Open menu" aria-expanded={menuOpen}>
            <Menu className="size-5" />
          </button>
          <div className="hidden items-center gap-5 lg:flex"><Brand /><Navigation hasDownloads={hasDownloads} /></div>
          <PlayerSearch />
          <div className="flex shrink-0 items-center gap-1.5 max-lg:ml-auto sm:gap-2.5">
            <button type="button" onClick={toggleTheme} className="rounded-md p-2 hover:bg-white/5 hover:text-white focus-visible:outline-white" aria-label={theme === 'dark' ? 'Use light colours' : 'Use dark colours'}>
              {theme === 'dark' ? <Sun className="size-[18px]" /> : <Moon className="size-[18px]" />}
            </button>
            {/* Only when the server has a sign-in provider. */}
            {me?.signInAvailable && (me.signedIn && me.player
              ? <AccountMenu player={me.player} onSignOut={doSignOut} />
              : <a href={signInUrl()} className="btn-secondary">Sign in</a>)}
          </div>
        </div>
      </header>

      {signOutError && (
        <Notice onDismiss={() => setSignOutError(null)}>Couldn't sign out ({signOutError}). You're still signed in; try again.</Notice>
      )}
      {signinError && (
        <Notice onDismiss={() => { params.delete('signin_error'); setParams(params, { replace: true }); }}>
          Sign-in didn't work: {errorCopy(SIGNIN_ERRORS, signinError, 'something went wrong. Try again.')}
        </Notice>
      )}

      <main id="main" tabIndex={-1} className="workspace mx-auto w-full max-w-[1600px] flex-1 px-3 py-4 outline-none sm:px-6 sm:py-5">
        {children}
      </main>
      <footer className="mx-auto flex w-full max-w-[1600px] flex-wrap justify-between gap-x-4 gap-y-1 px-3 pb-5 pt-2 text-[13px] text-ink-400 sm:px-6">
        <span>DorkNet, a private Rec Room server.</span>
        <span className="flex gap-4">
          <a className="hover:underline" href="https://github.com/DorkSquadRR/DorkNet">GitHub</a>
          <a className="hover:underline" href="/admin">Admin</a>
        </span>
      </footer>
    </div>
  );
}

function PlayerSearch() {
  const navigate = useNavigate();
  const [q, setQ] = useState('');
  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    const v = q.trim();
    if (!v) return;
    navigate(`/players?q=${encodeURIComponent(v)}`);
    setQ('');
  };
  return (
    <form role="search" onSubmit={submit} className="relative min-w-0 flex-1 max-lg:max-w-[460px] lg:ml-auto lg:max-w-[300px]">
      <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-side-mute" />
      <input
        type="search"
        value={q}
        onChange={e => setQ(e.target.value)}
        aria-label="Find a player"
        placeholder="Find a player"
        autoComplete="off"
        className="h-9 w-full rounded-md border border-transparent bg-side-on pl-9 pr-2.5 text-sm text-white [color-scheme:dark] placeholder:text-side-mute focus:border-side-mute focus:outline-none"
      />
    </form>
  );
}

function AccountMenu({ player, onSignOut }: { player: NonNullable<AccountMe['player']>; onSignOut: () => void }) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    const key = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { setOpen(false); wrap.current?.querySelector('button')?.focus(); }
    };
    document.addEventListener('mousedown', away);
    document.addEventListener('keydown', key);
    return () => { document.removeEventListener('mousedown', away); document.removeEventListener('keydown', key); };
  }, [open]);
  const close = () => setOpen(false);
  const row = 'block w-full px-3.5 py-2 text-left hover:bg-ink-850 focus-visible:-outline-offset-2';
  return (
    <div ref={wrap} className="relative" onBlur={e => { if (e.relatedTarget && !wrap.current?.contains(e.relatedTarget)) close(); }}>
      <button type="button" onClick={() => setOpen(o => !o)} aria-expanded={open} aria-label={`Your account, ${player.username}`} className="block rounded-full focus-visible:outline-white">
        <PlayerAvatar id={Number(player.id)} displayName={player.username} size={32} />
      </button>
      {open && (
        <div className="absolute right-0 top-full mt-2 w-56 rounded-lg border border-ink-800 bg-ink-950 py-1.5 text-ink-50 shadow-float">
          <Link to={`/players/${player.id}`} onClick={close} className={row}><b className="block">{player.username}</b><span className="text-[13px] text-ink-400">See your profile</span></Link>
          <Link to="/account" onClick={close} className={row}>Account</Link>
          <button type="button" onClick={() => { close(); onSignOut(); }} className={row}>Sign out</button>
        </div>
      )}
    </div>
  );
}

function Notice({ children, onDismiss }: { children: React.ReactNode; onDismiss: () => void }) {
  return (
    <div role="alert" className="problem flex items-center gap-3 !rounded-none sm:!px-6">
      <span className="min-w-0 flex-1">{children}</span>
      <button type="button" className="btn-secondary btn-sm shrink-0" onClick={onDismiss}>Dismiss</button>
    </div>
  );
}
