import { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import {
  Building2, Clock, LogOut, Megaphone, MessageSquare,
  Moon, Radio, Search, Settings, Sun, Users, X,
} from './Icons';
import { BrandMark } from './BrandMark';
import { CLIENT_BUILD } from '../lib/build';
import { useTheme } from '../lib/theme';
import { useOpenReports } from '../lib/useOpenReports';
import { useActiveInView } from '../lib/useActiveInView';

// Hub pages keep their sub-views behind `?tab=` (see useTabParam) and the
// settings page behind `#anchors`; the menu lists them under the active
// section so the page itself doesn't need a second menu on desktop.
interface Sub { label: string; tab?: string; hash?: string; to: string }
interface Item {
  label: string;
  to: string;
  icon: React.ReactNode;
  match: (path: string) => boolean;
  subs?: Sub[];
  reports?: boolean;
}

const primary: Item[] = [
  { label: 'Live', to: '/', icon: <Radio />, match: p => p === '/' },
  {
    label: 'Players', to: '/players', icon: <Users />, match: p => p.startsWith('/players'), reports: true,
    subs: [
      { label: 'Directory', to: '/players' },
      { label: 'Bans', tab: 'bans', to: '/players?tab=bans' },
      { label: 'Reports', tab: 'reports', to: '/players?tab=reports' },
    ],
  },
  {
    label: 'Rooms', to: '/rooms', icon: <Building2 />, match: p => p.startsWith('/rooms') || p.startsWith('/import-room'),
    subs: [
      { label: 'All rooms', to: '/rooms' },
      { label: 'Import a room', to: '/import-room' },
    ],
  },
  {
    label: 'Content', to: '/content', icon: <MessageSquare />, match: p => p.startsWith('/content'),
    subs: [
      { label: 'Community board', to: '/content' },
      { label: 'Loading tips', tab: 'tips', to: '/content?tab=tips' },
      { label: 'Charades words', tab: 'charades', to: '/content?tab=charades' },
    ],
  },
  { label: 'Broadcast', to: '/broadcast', icon: <Megaphone />, match: p => p.startsWith('/broadcast') },
];

const secondary: Item[] = [
  {
    label: 'Activity', to: '/activity', icon: <Clock />, match: p => p.startsWith('/activity'),
    subs: [
      { label: 'Audit log', to: '/activity' },
      { label: 'Player requests', tab: 'logs', to: '/activity?tab=logs' },
      { label: 'Test cases', tab: 'testcases', to: '/activity?tab=testcases' },
    ],
  },
  {
    label: 'Settings', to: '/settings', icon: <Settings />, match: p => p.startsWith('/settings'),
    subs: [
      { label: 'Server', to: '/settings' },
      { label: 'Game config', hash: '#game-config', to: '/settings#game-config' },
      { label: 'Circuits limits', hash: '#circuits', to: '/settings#circuits' },
      { label: 'Weekly challenges', hash: '#weekly', to: '/settings#weekly' },
      { label: 'Signup codes', tab: 'signup', to: '/settings?tab=signup' },
    ],
  },
];

function subActive(item: Item, sub: Sub, path: string, tab: string | null, hash: string): boolean {
  if (!item.subs) return false;
  // Rooms sub-items are separate routes rather than tabs.
  if (item.to === '/rooms') return sub.to === '/import-room' ? path.startsWith('/import-room') : !path.startsWith('/import-room');
  if ((sub.tab ?? null) !== tab) return false;
  const anchored = item.subs.some(s => s.hash && s.hash === hash);
  return sub.hash ? sub.hash === hash : !anchored;
}

export function Navigation({ open, onClose, onNavigate, onLogout, name }: {
  open: boolean;
  onClose: () => void;
  onNavigate: () => void;
  onLogout: () => void;
  name: string;
}) {
  const searchRef = useRef<HTMLInputElement>(null);
  const drawerRef = useRef<HTMLDivElement>(null);
  const reports = useOpenReports();

  // The open drawer is a modal dialog: focus moves in, Tab stays inside,
  // Escape closes it, and focus returns to whatever opened it.
  useEffect(() => {
    if (!open) return;
    const opener = document.activeElement as HTMLElement | null;
    const focusables = () => Array.from(
      drawerRef.current?.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), input:not([disabled])') ?? [],
    );
    focusables()[0]?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { onClose(); return; }
      if (e.key !== 'Tab') return;
      const items = focusables();
      if (items.length === 0) return;
      const first = items[0];
      const last = items[items.length - 1];
      const inside = drawerRef.current?.contains(document.activeElement);
      if (e.shiftKey && (document.activeElement === first || !inside)) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && (document.activeElement === last || !inside)) { e.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', onKey);
    const prev = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    // Widening past the menu breakpoint replaces the drawer with the desktop menu;
    // close the drawer so its focus trap and scroll lock go with it.
    const desktop = window.matchMedia('(min-width: 1200px)');
    const onDesktop = () => { if (desktop.matches) onClose(); };
    desktop.addEventListener('change', onDesktop);
    return () => {
      document.removeEventListener('keydown', onKey);
      desktop.removeEventListener('change', onDesktop);
      document.body.style.overflow = prev;
      if (opener?.isConnected) opener.focus();
    };
  }, [open, onClose]);

  // "/" jumps to the player search from anywhere that isn't a text field,
  // unless a dialog is open (focus belongs to the dialog then).
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
      const el = e.target as HTMLElement | null;
      if (el && (el.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(el.tagName))) return;
      if (document.querySelector('[aria-modal="true"]')) return;
      if (!searchRef.current || searchRef.current.offsetParent === null) return;
      e.preventDefault();
      searchRef.current.focus();
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, []);

  const props = { onNavigate, onLogout, name, reports };
  return (
    <>
      {/* Mobile drawer + scrim */}
      <div
        className={`min-[1200px]:hidden fixed inset-0 z-40 bg-black/50 transition-opacity ${open ? 'opacity-100' : 'pointer-events-none opacity-0'}`}
        onClick={onClose}
        aria-hidden="true"
      />
      <div
        ref={drawerRef}
        role="dialog"
        aria-modal={open ? 'true' : undefined}
        aria-label="Navigation"
        aria-hidden={!open}
        inert={!open}
        className={`min-[1200px]:hidden fixed inset-y-0 left-0 z-50 flex w-72 max-w-[85vw] flex-col border-r border-ink-800 bg-bar transition-transform duration-200 ${open ? 'translate-x-0 shadow-float' : '-translate-x-full'}`}
      >
        <NavigationBody {...props} onClose={onClose} mobile />
      </div>
      {/* Main menu and shared section links */}
      <header className="shrink-0 border-b border-ink-800 bg-bar" aria-label="Navigation">
        <NavigationBody {...props} searchRef={searchRef} />
      </header>
    </>
  );
}

function NavigationBody({ onNavigate, onLogout, onClose, name, reports, mobile, searchRef }: {
  onNavigate: () => void;
  onLogout: () => void;
  onClose?: () => void;
  name: string;
  reports: number | null;
  mobile?: boolean;
  searchRef?: React.RefObject<HTMLInputElement | null>;
}) {
  const location = useLocation();
  const navigate = useNavigate();
  const [theme, toggleTheme] = useTheme();
  const [query, setQuery] = useState('');
  const rawTab = new URLSearchParams(location.search).get('tab');

  const search = (e: React.FormEvent) => {
    e.preventDefault();
    const q = query.trim();
    navigate(q ? `/players?query=${encodeURIComponent(q)}` : '/players');
    setQuery('');
    onNavigate();
  };

  const items = [...primary, ...secondary];
  const current = items.find(item => item.match(location.pathname));
  const tab = current?.subs?.some(sub => sub.tab === rawTab) ? rawTab : null;
  const subStrip = useActiveInView<HTMLElement>(location.pathname + location.search + location.hash);
  const renderItem = (item: Item) => {
    const active = item.match(location.pathname);
    return (
      <div key={item.to}>
        <Link
          to={item.to}
          onClick={onNavigate}
          aria-current={active ? 'page' : undefined}
          className={`flex items-center gap-2.5 rounded-[5px] px-2 h-10 text-[15px] ${
            active ? 'bg-ink-800 font-medium text-ink-50' : 'text-ink-100 hover:bg-ink-850'
          }`}
        >
          <span className={active ? 'text-ink-50' : 'text-ink-400'}>{item.icon}</span>
          <span className="flex-1">{item.label}</span>
          {item.reports && !!reports && (
            <span className="text-xs font-medium text-warn tabular-nums" title={`${reports} open report${reports === 1 ? '' : 's'}`}>{reports}</span>
          )}
        </Link>
      </div>
    );
  };

  return (
    <>
      <div className={mobile ? 'flex h-full min-h-0 flex-col px-2.5 pb-2.5 pt-3' : 'top-menu'}>
        <div className={mobile ? 'flex items-center gap-2 px-2 pb-3' : 'wordmark'}>
          <BrandMark className="size-6" />
          <span className="font-semibold text-ink-50">DorkNet</span>
          <span className="ml-auto text-xs text-ink-400 tabular-nums" title="Rec Room client build">{CLIENT_BUILD}</span>
          {mobile && (
            <button onClick={onClose} className="-mr-1 ml-1 rounded-[5px] p-1 text-ink-400 hover:bg-ink-850 hover:text-ink-100" aria-label="Close menu">
              <X />
            </button>
          )}
        </div>

        <form onSubmit={search} className={mobile ? 'relative mb-3' : 'relative ml-auto w-44'} role="search">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-ink-400" />
          <input
            ref={searchRef}
            value={query}
            onChange={e => setQuery(e.target.value)}
            placeholder="Find a player"
            aria-label="Find a player"
            className={`input pl-8 pr-7 ${mobile ? 'py-2 text-[15px]' : ''}`}
          />
          {!mobile && <kbd className="pointer-events-none absolute right-2.5 top-1/2 -translate-y-1/2 font-sans text-xs text-ink-500">/</kbd>}
        </form>

        {mobile ? (
          <nav className="flex min-h-0 flex-1 flex-col gap-px overflow-y-auto">
            {items.map(renderItem)}
          </nav>
        ) : (
          <nav className="menu-links" aria-label="Main">
            {items.map(item => (
              <Link key={item.to} to={item.to} aria-current={current === item ? 'page' : undefined}>
                {item.label}
                {item.reports && !!reports && <span className="report-count">{reports}</span>}
              </Link>
            ))}
          </nav>
        )}

        <div className={mobile ? 'mt-2 flex items-center gap-1 border-t border-ink-800 pt-2' : 'flex items-center gap-1 max-w-40 text-sm'}>
          <span className="min-w-0 flex-1 truncate text-ink-200">{name}</span>
          <button
            onClick={toggleTheme}
            className="rounded-[5px] p-1.5 text-ink-400 hover:bg-ink-850 hover:text-ink-100"
            aria-label={theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
            title={theme === 'dark' ? 'Light theme' : 'Dark theme'}
          >
            {theme === 'dark' ? <Sun /> : <Moon />}
          </button>
          <button
            onClick={onLogout}
            className="rounded-[5px] p-1.5 text-ink-400 hover:bg-ink-850 hover:text-ink-100"
            aria-label="Sign out"
            title="Sign out"
          >
            <LogOut />
          </button>
        </div>
      </div>
      {!mobile && current?.subs && (
        <nav ref={subStrip} className="menu-links sub-menu" aria-label={current.label}>
          {current.subs.map(sub => (
            <Link key={sub.to} to={sub.to}
              aria-current={subActive(current, sub, location.pathname, tab, location.hash) ? 'page' : undefined}>
              {sub.label}
              {sub.tab === 'reports' && !!reports && <span className="report-count">{reports}</span>}
            </Link>
          ))}
        </nav>
      )}
    </>
  );
}
