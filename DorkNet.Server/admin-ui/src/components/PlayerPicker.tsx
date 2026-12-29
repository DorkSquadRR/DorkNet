import { useEffect, useId, useState } from 'react';
import { useLive } from '../lib/useLive';
import { nameOf, type PlayersTable } from '../lib/ops';
import { PlayerAvatar } from './PlayerAvatar';

export interface PickedPlayer {
  id: number;
  username: string;
  name: string;
  image?: string | null;
  online?: boolean;
}

// Find a player by typing part of a name. Arrow keys and Enter choose.
export function PlayerPicker({ label, onPick, exclude = [], autoFocus, placeholder = 'Name or account number' }: {
  label: string;
  onPick: (p: PickedPlayer) => void;
  exclude?: number[];
  autoFocus?: boolean;
  placeholder?: string;
}) {
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState(false);
  const [at, setAt] = useState(0);
  const id = useId();
  useEffect(() => {
    const t = window.setTimeout(() => setQuery(text.trim()), 200);
    return () => window.clearTimeout(t);
  }, [text]);
  const { data, error, stale } = useLive<PlayersTable>(
    query ? `/players/table?view=everyone&sort=seen&take=8&query=${encodeURIComponent(query)}` : null);
  const current = query === text.trim() && !stale;
  const found = query && data ? data.rows.filter(p => !exclude.includes(p.id)) : [];
  useEffect(() => { setAt(0); }, [query]);

  const pick = (i: number) => {
    const p = found[i];
    if (!p || !current) return;
    onPick({ id: p.id, username: p.username, name: nameOf(p), image: p.profileImageName, online: p.online });
    setText('');
    setQuery('');
    setOpen(false);
  };
  const show = open && text.trim() !== '';

  return (
    <div className="relative">
      <input
        role="combobox"
        aria-label={label}
        aria-expanded={show}
        aria-controls={`${id}-list`}
        aria-autocomplete="list"
        aria-activedescendant={show && found[at] ? `${id}-${at}` : undefined}
        value={text}
        placeholder={placeholder}
        autoComplete="off"
        data-autofocus={autoFocus || undefined}
        className="input"
        onChange={e => { setText(e.target.value); setOpen(true); }}
        onFocus={() => setOpen(true)}
        onBlur={() => setOpen(false)}
        onKeyDown={e => {
          if (!show) return;
          if (e.key === 'ArrowDown') setAt(i => Math.min(found.length - 1, i + 1));
          else if (e.key === 'ArrowUp') setAt(i => Math.max(0, i - 1));
          else if (e.key === 'Enter') pick(at);
          else return;
          e.preventDefault();
        }}
      />
      {show && (
        <ul id={`${id}-list`} role="listbox" aria-label={label} className="absolute inset-x-0 top-full z-20 mt-1 max-h-72 overflow-y-auto rounded-md border border-ink-700 bg-ink-950 py-1 shadow-float">
          {found.map((p, i) => (
            <li
              key={p.id}
              id={`${id}-${i}`}
              role="option"
              aria-selected={i === at}
              onMouseDown={e => { e.preventDefault(); pick(i); }}
              onMouseEnter={() => setAt(i)}
              className={`flex cursor-pointer items-center gap-2.5 px-3 py-1.5 ${i === at ? 'bg-tint' : ''}`}
            >
              <PlayerAvatar id={p.id} name={p.profileImageName} displayName={nameOf(p)} size={26} />
              <span className="min-w-0"><b className="font-semibold">{nameOf(p)}</b> <span className="text-[13px] text-ink-400">@{p.username}, #{p.id}</span></span>
            </li>
          ))}
          {found.length === 0 && (
            <li className="px-3 py-2 text-[13px] text-ink-400">{error ? `Couldn't search: ${error}` : current ? 'No player with that name.' : 'Searching…'}</li>
          )}
        </ul>
      )}
    </div>
  );
}
