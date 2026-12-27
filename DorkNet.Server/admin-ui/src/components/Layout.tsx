import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { Link, Outlet, useLocation, useNavigate, useNavigationType } from 'react-router';
import { clearSession, getMe, notifyAuthChange, subscribeAuth } from '../lib/auth';
import { plural } from '../lib/ops';
import { SummaryProvider, useSummary } from '../lib/summary';
import { useTheme } from '../lib/theme';
import { AnnounceDialog, type AnnounceMode } from './Announce';
import { LogOut, Menu, Moon, Search, Sun } from './Icons';
import { useDialog } from './Modal';
import { Navigation } from './Navigation';
import { PlayerActionsProvider } from './PlayerActions';
import { PlayerAvatar } from './PlayerAvatar';
import { SearchBox } from './SearchBox';
import { Status } from './Status';

export function Layout() {
  return (
    <SummaryProvider>
      <PlayerActionsProvider>
        <Shell />
      </PlayerActionsProvider>
    </SummaryProvider>
  );
}

function Shell() {
  const location = useLocation();
  const how = useNavigationType();
  const [menuOpen, setMenuOpen] = useState(false);
  const [searchOpen, setSearchOpen] = useState(false);
  const [announce, setAnnounce] = useState<AnnounceMode | null>(null);
  const [, toggleTheme] = useTheme();
  const closeMenu = useCallback(() => setMenuOpen(false), []);
  const closeSearch = useCallback(() => setSearchOpen(false), []);
  const menu = useDialog(menuOpen, closeMenu);

  useEffect(() => { setMenuOpen(false); }, [location.key]);
  // A new page starts at its top; going back returns to where you were.
  useEffect(() => { if (how !== 'POP' && !location.hash) window.scrollTo(0, 0); }, [location.pathname]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        // Not over an open dialog: what was typed there would be out of reach.
        if (searchOpen) setSearchOpen(false);
        else if (!document.querySelector('[aria-modal="true"]')) setSearchOpen(true);
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [searchOpen]);

  return (
    <div className="min-h-screen lg:grid lg:grid-cols-[212px_minmax(0,1fr)]">
      <a href="#main" className="sr-only z-50 rounded-md bg-ink-950 px-3 py-2 focus:not-sr-only focus:fixed focus:left-2 focus:top-2">Skip to the page</a>
      <aside className="sticky top-0 hidden h-screen overflow-y-auto bg-side lg:block"><Navigation /></aside>
      {menuOpen && (
        <div className="fixed inset-0 z-40 bg-[rgb(25_20_50/0.55)] lg:hidden" onMouseDown={e => { if (e.target === e.currentTarget) closeMenu(); }}>
          <div ref={menu} role="dialog" aria-modal="true" aria-label="Menu" tabIndex={-1} className="h-full w-[260px] max-w-[85vw] overflow-y-auto bg-side outline-none"><Navigation /></div>
        </div>
      )}
      <div className="flex min-w-0 flex-col">
        <header className="sticky top-0 z-30 flex h-14 shrink-0 items-center gap-2 border-b border-ink-800 bg-ink-950 px-3 sm:gap-3.5 sm:px-6">
          <button type="button" onClick={() => setMenuOpen(true)} className="rounded-md p-2 hover:bg-ink-850 lg:hidden" aria-label="Open menu" aria-expanded={menuOpen}>
            <Menu className="size-5" />
          </button>
          <button
            type="button"
            onClick={() => setSearchOpen(true)}
            aria-label="Find a player, room, setting or action"
            aria-keyshortcuts="Control+K"
            className="flex h-9 min-w-0 flex-1 items-center gap-2.5 rounded-md border border-ink-700 pl-3 pr-1.5 text-left text-ink-400 hover:border-ink-600 sm:max-w-[460px]"
          >
            <Search />
            <span className="min-w-0 flex-1 truncate"><span className="max-sm:hidden">Find a player, room, setting or action</span><span className="sm:hidden">Search</span></span>
            <kbd className="max-sm:hidden">Ctrl K</kbd>
          </button>
          <div className="ml-auto flex items-center gap-2.5 sm:gap-3.5">
            <Problems />
            <button type="button" onClick={() => setAnnounce('message')} className="btn-secondary max-sm:hidden">Announce</button>
            <AccountMenu />
          </div>
        </header>
        <main id="main" tabIndex={-1} className="workspace mx-auto w-full max-w-[1600px] flex-1 px-3 py-4 outline-none sm:px-6 sm:py-5">
          <Outlet />
        </main>
      </div>
      <SearchBox open={searchOpen} onClose={closeSearch} onAnnounce={setAnnounce} onTheme={toggleTheme} />
      {announce && <AnnounceDialog mode={announce} onClose={() => setAnnounce(null)} />}
    </div>
  );
}

// Always in view, so a fault is noticed from any page.
function Problems() {
  const { data, error } = useSummary();
  if (error) return <span role="status" title={error}><Status kind="bad"><span className="max-sm:hidden">Can't reach the server</span><span className="sm:hidden">Offline</span></Status></span>;
  if (!data || data.problems.length === 0) return null;
  const down = data.problems.some(p => p.key === 'database' || p.key === 'cache');
  return (
    <Link to="/health" className="rounded-md px-1 hover:underline">
      <Status kind={down ? 'bad' : 'warn'}>{plural(data.problems.length, 'problem')}</Status>
    </Link>
  );
}

function AccountMenu() {
  const navigate = useNavigate();
  const me = useSyncExternalStore(subscribeAuth, getMe, () => null);
  const [theme, toggleTheme] = useTheme();
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const name = me?.displayName || me?.username || 'Admin';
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
  const logout = () => {
    clearSession();
    notifyAuthChange();
    navigate('/login', { replace: true });
  };
  const row = 'flex w-full items-center gap-2.5 px-3.5 py-2 text-left hover:bg-ink-850 focus-visible:-outline-offset-2';
  return (
    <div ref={wrap} className="relative" onBlur={e => { if (e.relatedTarget && !wrap.current?.contains(e.relatedTarget)) setOpen(false); }}>
      <button type="button" onClick={() => setOpen(o => !o)} aria-expanded={open} aria-label={`Your account, ${name}`} className="block rounded-full">
        <PlayerAvatar id={me?.id} displayName={name} size={32} />
      </button>
      {open && (
        <div className="absolute right-0 top-full mt-2 w-56 rounded-lg border border-ink-800 bg-ink-950 py-1.5 shadow-float">
          {me && <Link to={`/players/${me.id}`} onClick={() => setOpen(false)} className={row}><span><b className="block">{name}</b><span className="text-[13px] text-ink-400">@{me.username}</span></span></Link>}
          <button type="button" onClick={toggleTheme} className={row}>{theme === 'dark' ? <Sun /> : <Moon />}{theme === 'dark' ? 'Use light colours' : 'Use dark colours'}</button>
          <button type="button" onClick={logout} className={row}><LogOut />Sign out</button>
        </div>
      )}
    </div>
  );
}
