import { useEffect, useId, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useNavigate } from 'react-router';
import { relativeTime } from '../lib/format';
import { NAV, SETTINGS_INDEX } from '../lib/nav';
import { isBanned, nameOf, plural, type SearchResults } from '../lib/ops';
import { useLive } from '../lib/useLive';
import type { AnnounceMode } from './Announce';
import { Search } from './Icons';
import { useDialog } from './Modal';
import { usePlayerActions, type Target } from './PlayerActions';

interface Option {
  key: string;
  label: string;
  note?: string;
  run: () => void;
  // Opens something to look at. Enter pressed before the answer is in only
  // ever follows one of these, never an action.
  place: boolean;
}
interface Group { title: string; options: Option[] }

const matches = (query: string, ...texts: string[]) => {
  const all = texts.join(' ').toLowerCase();
  return query.toLowerCase().split(/\s+/).every(w => all.includes(w));
};

// "ban sage" looks for sage and offers the ban first.
const VERBS: Record<string, string> = { kick: 'kick', ban: 'ban', unban: 'unban', move: 'move', give: 'give', gift: 'give' };
function split(text: string): { verb: string | null; subject: string } {
  const [, word, rest] = /^(\S+)\s+(.+)$/.exec(text) ?? [];
  const verb = word && VERBS[word.toLowerCase()];
  return verb ? { verb, subject: rest } : { verb: null, subject: text };
}

// Ctrl K: go anywhere or act on anyone by name.
export function SearchBox({ open, onClose, onAnnounce, onTheme }: {
  open: boolean;
  onClose: () => void;
  onAnnounce: (mode: AnnounceMode) => void;
  onTheme: () => void;
}) {
  const box = useDialog(open, onClose);
  if (!open) return null;
  return createPortal(
    <div className="fixed inset-0 z-40 bg-[rgb(25_20_50/0.5)] px-3 pt-[8vh] sm:pt-[84px]" onMouseDown={e => { if (e.target === e.currentTarget) onClose(); }}>
      <div ref={box} role="dialog" aria-modal="true" aria-label="Search" tabIndex={-1} className="mx-auto flex max-h-[80vh] w-full max-w-[640px] flex-col overflow-hidden rounded-[10px] bg-ink-950 shadow-float outline-none">
        <Results onClose={onClose} onAnnounce={onAnnounce} onTheme={onTheme} />
      </div>
    </div>,
    document.body,
  );
}

function Results({ onClose, onAnnounce, onTheme }: { onClose: () => void; onAnnounce: (mode: AnnounceMode) => void; onTheme: () => void }) {
  const navigate = useNavigate();
  const act = usePlayerActions();
  const id = useId();
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const [at, setAt] = useState(0);
  const [enterWaiting, setEnterWaiting] = useState(false);
  const list = useRef<HTMLDivElement>(null);
  const typed = text.trim();
  const { verb, subject } = split(typed);
  useEffect(() => {
    const t = window.setTimeout(() => setQuery(subject), 150);
    return () => window.clearTimeout(t);
  }, [subject]);
  const { data, error, stale } = useLive<SearchResults>(query ? `/search?q=${encodeURIComponent(query)}` : null);
  const found = typed && query ? data : null;
  const current = !typed || (query === subject && !stale && (!!data || !!error));

  const groups = useMemo<Group[]>(() => {
    const go = (to: string) => () => { onClose(); navigate(to); };
    const dialog = (run: () => void) => () => { onClose(); run(); };
    const pages: Option[] = NAV.flatMap(g => g.items)
      .filter(i => !typed || matches(typed, i.label, i.words ?? ''))
      .map(i => ({ key: `page-${i.to}`, label: i.label, run: go(i.to), place: true }));
    const tools: Option[] = [
      { label: 'Announce to everyone online', words: 'broadcast message', run: dialog(() => onAnnounce('message')) },
      { label: 'Start maintenance', words: 'restart countdown shutdown', run: dialog(() => onAnnounce('maintenance')) },
      { label: 'Give an item to someone', words: 'gift tokens xp', run: dialog(() => act('give', [])) },
      { label: 'Reset a password', words: 'login forgot', run: dialog(() => act('password', [])) },
      { label: 'Switch between light and dark', words: 'theme colours', run: dialog(onTheme) },
    ].filter(t => !typed || matches(typed, t.label, t.words)).map(t => ({ key: `tool-${t.label}`, label: t.label, run: t.run, place: false }));
    if (!typed) return [{ title: 'Do something', options: tools }, { title: 'Go to', options: pages }];

    const players: Option[] = (found?.players ?? []).map(p => ({
      key: `player-${p.id}`,
      label: nameOf(p),
      note: [
        nameOf(p).toLowerCase() === p.username.toLowerCase() ? null : `@${p.username}`,
        `Level ${p.level}`,
        isBanned(p.bannedUntil) ? 'banned' : p.online ? (p.roomName ? `in ${p.roomName} now` : 'online now') : `last seen ${relativeTime(p.lastSeenAt)}`,
        p.reports ? plural(p.reports, 'report') : null,
      ].filter(Boolean).join(', '),
      run: go(`/players/${p.id}`),
      place: true,
    }));
    const top = found?.players[0];
    const actions: Option[] = [];
    if (top) {
      const name = nameOf(top);
      const target: Target = { id: top.id, username: top.username, name, isAdmin: top.isAdmin, online: top.online, bannedUntil: top.bannedUntil, roomName: top.roomName };
      const add = (key: 'kick' | 'ban' | 'unban' | 'move' | 'give' | 'password', label: string, note?: string) =>
        actions.push({ key: `do-${key}`, label, note, run: dialog(() => act(key, [target])), place: false });
      if (top.online) add('kick', `Kick ${name}…`, top.roomName ? `From ${top.roomName}` : undefined);
      if (isBanned(top.bannedUntil)) add('unban', `Lift the ban on ${name}…`);
      else if (!top.isAdmin) add('ban', `Ban ${name}…`, 'Asks how long and why');
      if (top.online) add('move', `Move ${name} to a room…`);
      add('give', `Give ${name} an item…`);
      add('password', `Reset the password of ${name}…`);
    }
    const rooms: Option[] = (found?.rooms ?? []).map(r => ({
      key: `room-${r.id}`,
      label: r.name,
      note: [r.ownerName ? `By ${r.ownerName}` : null, plural(r.visitCount, 'visit'), r.archived ? 'archived' : r.playersNow ? `${plural(r.playersNow, 'player')} there now` : 'nobody there now'].filter(Boolean).join(', '),
      run: go(`/rooms/${r.id}`),
      place: true,
    }));
    // The action asked for by name comes first, then the rest.
    if (verb) actions.sort((a, b) => Number(b.key === `do-${verb}`) - Number(a.key === `do-${verb}`));
    const settings: Option[] = SETTINGS_INDEX.filter(s => matches(typed, s.label, s.words, 'setting'))
      .map(s => ({ key: `setting-${s.label}`, label: s.label, run: go(`/settings#${s.section}`), place: true }));
    const doing = { title: 'Do something', options: [...actions, ...tools] };
    const people = { title: 'Players', options: players };
    return [
      ...(verb ? [doing, people] : [people, doing]),
      { title: 'Rooms', options: rooms },
      { title: 'Settings', options: settings.slice(0, 6) },
      { title: 'Pages', options: pages },
    ].filter(g => g.options.length > 0);
  }, [typed, verb, found, act, navigate, onAnnounce, onClose, onTheme]);

  const options = groups.flatMap(g => g.options);
  const chosen = Math.min(at, options.length - 1);
  useEffect(() => { setAt(0); setEnterWaiting(false); }, [typed]);
  useEffect(() => {
    if (!enterWaiting || !current) return;
    setEnterWaiting(false);
    const first = options[0];
    if (first?.place) first.run();
  }, [enterWaiting, current]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    list.current?.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' });
  }, [chosen]);

  const onKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') setAt(Math.max(0, Math.min(options.length - 1, chosen + 1)));
    else if (e.key === 'ArrowUp') setAt(Math.max(0, chosen - 1));
    else if (e.key === 'Enter' && !e.nativeEvent.isComposing) { if (current) options[chosen]?.run(); else setEnterWaiting(true); }
    else return;
    e.preventDefault();
  };

  let index = -1;
  return (
    <>
      <div className="flex items-center gap-3 border-b border-ink-800 px-4">
        <Search className="size-[18px] text-ink-400" />
        <input
          data-autofocus
          role="combobox"
          aria-label="Find a player, room, setting or action"
          aria-expanded="true"
          aria-controls={`${id}-list`}
          aria-autocomplete="list"
          aria-activedescendant={options[chosen] ? `${id}-${chosen}` : undefined}
          value={text}
          onChange={e => setText(e.target.value)}
          onKeyDown={onKeyDown}
          placeholder="Find a player, room, setting or action"
          autoComplete="off"
          spellCheck={false}
          className="h-[54px] min-w-0 flex-1 bg-transparent text-[17px] outline-none placeholder:text-ink-500"
        />
      </div>
      <div ref={list} id={`${id}-list`} role="listbox" aria-label="Results" className="min-h-0 flex-1 overflow-y-auto pb-2">
        {groups.map(g => (
          <div key={g.title} role="group" aria-label={g.title}>
            <div className="px-4 pb-1 pt-3 text-[13px] font-semibold text-ink-400">{g.title}</div>
            {g.options.map(o => {
              const i = ++index;
              return (
                <div
                  key={o.key}
                  id={`${id}-${i}`}
                  role="option"
                  aria-selected={i === chosen}
                  onMouseMove={() => { if (i !== chosen) setAt(i); }}
                  onClick={() => { if (current || o.place) o.run(); }}
                  className={`flex cursor-pointer items-baseline gap-2.5 px-4 py-[7px] ${i === chosen ? 'bg-tint' : ''}`}
                >
                  <b className="shrink-0 font-semibold">{o.label}</b>
                  {o.note && <span className="min-w-0 truncate text-[13px] text-ink-400">{o.note}</span>}
                </div>
              );
            })}
          </div>
        ))}
        {typed && !current && <div className="px-4 pt-3 text-[13px] text-ink-400" role="status">Searching…</div>}
        {typed && error && !stale && <div className="px-4 pt-3 text-[13px] text-danger" role="alert">Couldn't search players and rooms: {error}</div>}
        {current && options.length === 0 && !error && <div className="px-4 py-8 text-center text-ink-400">Nothing called “{typed}”.</div>}
      </div>
      <div className="hidden border-t border-ink-800 bg-ink-900 px-4 py-2 text-[13px] text-ink-400 sm:block">Up and down to choose, Enter to open, Esc to close</div>
    </>
  );
}
