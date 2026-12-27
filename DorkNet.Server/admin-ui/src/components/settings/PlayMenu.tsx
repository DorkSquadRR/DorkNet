import { useState } from 'react';
import type { BaseRooms, Door, Doors, PlayMenuTags } from '../../lib/settings';
import { Plus, Trash } from '../Icons';

export interface EditProps<T> { value: T; onChange: (next: T) => void }

export function PlayMenuSettings({ value, onChange }: EditProps<PlayMenuTags>) {
  return (
    <div className="grid gap-5 lg:grid-cols-3">
      <TagList label="Pinned" tags={value.pinnedTags} max={16} onChange={pinnedTags => onChange({ ...value, pinnedTags })} />
      <TagList label="Popular" tags={value.popularTags} max={32} onChange={popularTags => onChange({ ...value, popularTags })} />
      <TagList label="Trending" tags={value.trendingTags} max={32} onChange={trendingTags => onChange({ ...value, trendingTags })} />
    </div>
  );
}

function TagList({ label, tags, max, onChange }: { label: string; tags: string[]; max: number; onChange: (tags: string[]) => void }) {
  const [draft, setDraft] = useState('');
  const next = draft.trim().replace(/^#+/, '').toLowerCase();
  const full = tags.length >= max;
  const add = () => {
    if (!next || full) return;
    if (!tags.includes(next)) onChange([...tags, next]);
    setDraft('');
  };
  return (
    <div>
      <div className="mb-1 flex items-baseline justify-between"><span className="label">{label}</span><span className="text-[13px] text-ink-400">{tags.length} of {max}</span></div>
      <div className="flex gap-2">
        <input value={draft} onChange={e => setDraft(e.target.value)} onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add(); } }} className="input" placeholder="paintball" aria-label={`Add a tag to ${label.toLowerCase()}`} />
        <button type="button" onClick={add} disabled={!next || full} className="btn-secondary">Add</button>
      </div>
      <div className="mt-2.5 flex flex-wrap gap-1.5">
        {tags.map(tag => (
          <span key={tag} className="inline-flex items-center rounded-md bg-ink-850 pl-2 text-[13px]">
            #{tag}
            <button type="button" onClick={() => onChange(tags.filter(t => t !== tag))} className="px-2 py-1 text-ink-400 hover:text-danger" aria-label={`Remove ${tag} from ${label.toLowerCase()}`}>×</button>
          </span>
        ))}
        {tags.length === 0 && <span className="text-[13px] text-ink-400">None. Saving an empty list brings the defaults back.</span>}
      </div>
    </div>
  );
}

export function DoorSettings({ value, onChange }: EditProps<Doors>) {
  const update = (index: number, patch: Partial<Door>) =>
    onChange({ ...value, doors: value.doors.map((d, i) => i === index ? { ...d, ...patch } : d) });
  return (
    <div>
      <div className="table-scroll -mx-4 sm:-mx-[18px]">
        <table className="data min-w-[640px]">
          <thead><tr><th>Door</th><th>Name on the sign</th><th>Shows rooms with</th><th><span className="sr-only">Remove</span></th></tr></thead>
          <tbody>
            {value.doors.map((door, i) => (
              <tr key={i}>
                <td><input aria-label={`Key of door ${i + 1}`} value={door.key} onChange={e => update(i, { key: e.target.value })} className="input font-mono text-xs" placeholder="Shooters" /></td>
                <td><input aria-label={`Name of door ${i + 1}`} value={door.title} onChange={e => update(i, { title: e.target.value })} className="input" placeholder="Shooters" /></td>
                <td><input aria-label={`Tags of door ${i + 1}`} value={door.query} onChange={e => update(i, { query: e.target.value })} className="input font-mono text-xs" placeholder="#paintball|#lasertag" /></td>
                <td className="num"><button type="button" className="btn-ghost btn-sm" aria-label={`Remove the door ${door.title}`} onClick={() => onChange({ ...value, doors: value.doors.filter((_, n) => n !== i) })}><Trash /></button></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {value.doors.length === 0 && <p className="py-3 text-ink-400">No doors. Saving an empty list brings the defaults back.</p>}
      <button type="button" className="btn-secondary mt-3" onClick={() => onChange({ ...value, doors: [...value.doors, { key: 'New', title: 'New', query: '#tag' }] })}><Plus /> Add a door</button>
    </div>
  );
}

export function BaseRoomSettings({ value, onChange }: EditProps<BaseRooms>) {
  const { names, available } = value;
  const set = (next: string[]) => onChange({ ...value, names: next });
  const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
  const move = (i: number, by: -1 | 1) => {
    const next = [...names];
    [next[i], next[i + by]] = [next[i + by], next[i]];
    set(next);
  };
  return (
    <div>
      <ol className="divide-y divide-ink-800">
        {names.map((name, i) => (
          <li key={name} className="flex items-center gap-2 py-1.5">
            <span className="w-6 text-right text-[13px] tabular-nums text-ink-400">{i + 1}</span>
            <span className="min-w-0 flex-1 font-medium">{name}{!available.some(a => same(a.name, name)) && <span className="badge-junior ml-2">No such room</span>}</span>
            <button type="button" className="btn-ghost btn-sm" onClick={() => move(i, -1)} disabled={i === 0} aria-label={`Move ${name} up`}>↑</button>
            <button type="button" className="btn-ghost btn-sm" onClick={() => move(i, 1)} disabled={i === names.length - 1} aria-label={`Move ${name} down`}>↓</button>
            <button type="button" className="btn-ghost btn-sm" onClick={() => set(names.filter((_, n) => n !== i))} aria-label={`Remove ${name}`}><Trash /></button>
          </li>
        ))}
      </ol>
      {names.length === 0 && <p className="py-2 text-ink-400">No base rooms. Saving an empty list brings the defaults back.</p>}
      <select className="input mt-3 sm:!w-72" value="" aria-label="Add a base room" onChange={e => { if (e.target.value) set([...names, e.target.value]); }}>
        <option value="">Add a room…</option>
        {available.filter(a => !names.some(n => same(n, a.name))).map(a => <option key={a.name}>{a.name}</option>)}
      </select>
    </div>
  );
}
