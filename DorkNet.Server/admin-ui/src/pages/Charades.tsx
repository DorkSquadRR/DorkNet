import { useEffect, useMemo, useState } from 'react';
import { api, get } from '../lib/api';
import { relativeTime } from '../lib/format';
import { plural } from '../lib/ops';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { Status } from '../components/Status';
import { useToast } from '../components/Toast';
import { Plus, Trash } from '../components/Icons';

// Difficulty values mirror the client CNMMMNJJDMM enum (verified in the
// 2023.03.21 il2cpp dump). The Charades slot uses easy/hard/very-hard; the
// Icebreakers slot uses its own value so cards group correctly in-game.
const DIFFICULTIES = [
  { value: 0, label: 'Easy' },
  { value: 1, label: 'Hard' },
  { value: 10, label: 'Very hard' },
  { value: 20, label: 'Icebreaker' },
] as const;

// The three baked client card-source slots. Each is fed by whichever
// library list its binding points at.
const SLOTS = [
  {
    key: 'charades' as const,
    title: 'Charades',
    blurb: 'The main 3D Charades deck players draw from.',
  },
  {
    key: 'charadesAprilFoolsDay' as const,
    title: 'April Fools',
    blurb: 'The seasonal "impossible to explain" deck.',
  },
  {
    key: 'icebreakers' as const,
    title: 'Icebreakers',
    blurb: 'Prompt-style cards for the Icebreakers card box.',
  },
];

interface CharadesWord {
  text: string;
  difficulty: number;
}

interface WordList {
  id: number;
  name: string;
  words: CharadesWord[];
  isBuiltIn: boolean;
  updatedAt: string;
}

interface SlotBindings {
  charades: number;
  charadesAprilFoolsDay: number;
  icebreakers: number;
}

interface WordListsResponse {
  lists: WordList[];
  bindings: SlotBindings;
}

export function Charades() {
  const [lists, setLists] = useState<WordList[] | null>(null);
  const [bindings, setBindings] = useState<SlotBindings | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [deleting, setDeleting] = useState<number | null>(null);
  const toast = useToast();

  const load = async () => {
    try {
      const data = await get<WordListsResponse>('/charades/wordlists');
      setLists(data.lists);
      setBindings(data.bindings);
      setErr(null);
    } catch (e) {
      setErr((e as Error).message);
    }
  };

  useEffect(() => { void load(); }, []);

  const updateLocal = (idx: number, next: WordList) => {
    setLists(cur => {
      if (!cur) return cur;
      const copy = cur.slice();
      copy[idx] = next;
      return copy;
    });
  };

  const addNew = async () => {
    setBusy(true);
    try {
      const created = await api<WordList>('/charades/wordlists', {
        method: 'POST',
        body: { Name: 'New list', Words: [] },
      });
      setLists([...(lists ?? []), created]);
      toast.push('List created.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  const saveList = async (idx: number) => {
    if (!lists) return;
    const l = lists[idx];
    try {
      const saved = await api<WordList>(`/charades/wordlists/${l.id}`, {
        method: 'PUT',
        body: { Name: l.name, Words: l.words },
      });
      updateLocal(idx, saved);
      toast.push(`${saved.name} is saved.`, 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  const removeList = async (idx: number) => {
    if (!lists) return;
    const l = lists[idx];
    try {
      await api(`/charades/wordlists/${l.id}`, { method: 'DELETE' });
      setLists(lists.filter((_, i) => i !== idx));
      // Reflect any binding fallback locally.
      setBindings(cur => cur ? {
        charades: cur.charades === l.id ? 0 : cur.charades,
        charadesAprilFoolsDay: cur.charadesAprilFoolsDay === l.id ? 0 : cur.charadesAprilFoolsDay,
        icebreakers: cur.icebreakers === l.id ? 0 : cur.icebreakers,
      } : cur);
      toast.push('List deleted.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  const importInto = async (idx: number, text: string, defaultDifficulty: number, replace: boolean) => {
    if (!lists) return;
    const l = lists[idx];
    try {
      const saved = await api<WordList>(`/charades/wordlists/${l.id}/import`, {
        method: 'POST',
        body: { Text: text, DefaultDifficulty: defaultDifficulty, Replace: replace },
      });
      updateLocal(idx, saved);
      toast.push(replace ? 'The cards are replaced.' : 'The cards are added.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  const saveBindings = async () => {
    if (!bindings) return;
    setBusy(true);
    try {
      const saved = await api<SlotBindings>('/charades/bindings', {
        method: 'PUT',
        body: {
          Charades: bindings.charades,
          CharadesAprilFoolsDay: bindings.charadesAprilFoolsDay,
          Icebreakers: bindings.icebreakers,
        },
      });
      setBindings(saved);
      toast.push('Saved. Players get it the next time they join a room.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  const doomed = deleting !== null ? lists?.[deleting] : null;
  return (
    <div>
      <PageHeader
        title="Charades words"
        blurb="Keep as many word lists as you like, and choose which one each card box in the game uses."
        actions={<button type="button" onClick={addNew} className="btn-primary" disabled={busy || !lists}><Plus /> New list</button>}
      />
      {err && <LoadError what="the word lists" error={err} onRetry={load} className="mb-3.5" />}
      {lists === null && !err && <Loading what="word lists" />}

      {lists && bindings && (
        <Panel title="Used in the game" className="mb-3.5" aside="Players get a change the next time they join a room">
          <div className="grid gap-4 md:grid-cols-3">
            {SLOTS.map(slot => (
              <label key={slot.key} className="block">
                <span className="label mb-1 block">{slot.title}</span>
                <select className="input" value={bindings[slot.key]} onChange={e => setBindings({ ...bindings, [slot.key]: Number(e.target.value) })}>
                  <option value={0}>The built-in words</option>
                  {lists.map(l => <option key={l.id} value={l.id}>{l.name} ({l.words.length})</option>)}
                </select>
                <span className="mt-1 block text-[13px] text-ink-400">{slot.blurb}</span>
              </label>
            ))}
          </div>
          <button type="button" onClick={saveBindings} disabled={busy} className="btn-primary mt-4">{busy ? 'Saving…' : 'Save'}</button>
        </Panel>
      )}
      {lists?.length === 0 && <div className="card"><Empty title="No word lists yet" blurb="The game uses its built-in words." /></div>}

      {lists && (
        <div className="grid gap-3.5">
          {lists.map((l, i) => (
            <ListEditor
              key={l.id}
              list={l}
              liveSlots={liveSlotsFor(l.id, bindings)}
              onChange={next => updateLocal(i, next)}
              onSave={() => saveList(i)}
              onRemove={() => setDeleting(i)}
              onImport={(text, diff, replace) => importInto(i, text, diff, replace)}
            />
          ))}
        </div>
      )}
      <Confirm
        open={!!doomed}
        onClose={() => setDeleting(null)}
        title={`Delete ${doomed?.name || 'this list'}`}
        body={doomed && liveSlotsFor(doomed.id, bindings).length > 0
          ? `The game uses it for ${liveSlotsFor(doomed.id, bindings).join(' and ')}. That goes back to the built-in words.`
          : "Its words are gone for good. The game doesn't use this list."}
        confirmLabel="Delete list"
        destructive
        onConfirm={() => removeList(deleting!)}
      />
    </div>
  );
}

function liveSlotsFor(id: number, bindings: SlotBindings | null): string[] {
  if (!bindings) return [];
  const out: string[] = [];
  if (bindings.charades === id) out.push('Charades');
  if (bindings.charadesAprilFoolsDay === id) out.push('April Fools');
  if (bindings.icebreakers === id) out.push('Icebreakers');
  return out;
}

function ListEditor({
  list,
  liveSlots,
  onChange,
  onSave,
  onRemove,
  onImport,
}: {
  list: WordList;
  liveSlots: string[];
  onChange: (next: WordList) => void;
  onSave: () => void;
  onRemove: () => void;
  onImport: (text: string, defaultDifficulty: number, replace: boolean) => void;
}) {
  const [open, setOpen] = useState(false);
  const [pasteText, setPasteText] = useState('');
  const [pasteDifficulty, setPasteDifficulty] = useState(0);
  const [pasteReplace, setPasteReplace] = useState(false);

  const counts = useMemo(() => {
    const by = new Map<number, number>();
    for (const w of list.words) by.set(w.difficulty, (by.get(w.difficulty) ?? 0) + 1);
    return by;
  }, [list.words]);

  const setWord = (idx: number, patch: Partial<CharadesWord>) => {
    const words = list.words.slice();
    words[idx] = { ...words[idx], ...patch };
    onChange({ ...list, words });
  };
  const removeWord = (idx: number) => {
    onChange({ ...list, words: list.words.filter((_, i) => i !== idx) });
  };
  const addWord = () => {
    onChange({ ...list, words: [...list.words, { text: '', difficulty: 0 }] });
  };

  const runImport = () => {
    if (!pasteText.trim()) return;
    onImport(pasteText, pasteDifficulty, pasteReplace);
    setPasteText('');
  };

  return (
    <section className="card p-4 sm:px-[18px]" aria-label={list.name}>
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <div className="min-w-0 flex-1 basis-52">
          <h2>{list.name || 'Untitled'}</h2>
          <div className="text-[13px] text-ink-400">
            {plural(list.words.length, 'card')}{list.words.length > 0 && `: ${DIFFICULTIES.filter(d => counts.get(d.value)).map(d => `${counts.get(d.value)} ${d.label.toLowerCase()}`).join(', ')}`}. Saved {relativeTime(list.updatedAt)}.
          </div>
        </div>
        {liveSlots.length > 0 && <Status kind="ok">Used for {liveSlots.join(' and ')}</Status>}
        {list.isBuiltIn && <span className="badge-neutral">Built in</span>}
        <button type="button" onClick={() => setOpen(o => !o)} aria-expanded={open} className="btn-secondary">{open ? 'Close' : 'Edit'}</button>
      </div>
      {open && (
        <div className="mt-4 space-y-6 border-t border-ink-800 pt-4">
          <label className="block max-w-md"><span className="label mb-1 block">Name of the list</span><input value={list.name} onChange={e => onChange({ ...list, name: e.target.value })} className="input" maxLength={128} /></label>
          <div>
            <h3 className="mb-2">Cards</h3>
            <div className="space-y-1.5">
              {list.words.map((w, i) => (
                <div key={i} className="flex items-center gap-2">
                  <input value={w.text} onChange={e => setWord(i, { text: e.target.value })} aria-label={`Card ${i + 1}`} className="input min-w-0 flex-1" maxLength={256} />
                  <select value={w.difficulty} onChange={e => setWord(i, { difficulty: Number(e.target.value) })} aria-label={`Difficulty of card ${i + 1}`} className="input !w-32 shrink-0">
                    {DIFFICULTIES.map(d => <option key={d.value} value={d.value}>{d.label}</option>)}
                  </select>
                  <button type="button" onClick={() => removeWord(i)} className="btn-ghost !px-2" aria-label={`Remove card ${i + 1}, ${w.text}`}><Trash /></button>
                </div>
              ))}
            </div>
            <button type="button" onClick={addWord} className="btn-secondary mt-2"><Plus /> Add a card</button>
          </div>
          <div>
            <h3>Paste many at once</h3>
            <p className="mb-2 text-[13px] text-ink-400">One card on each line. Put <code className="font-mono text-xs">| easy</code>, <code className="font-mono text-xs">| hard</code>, <code className="font-mono text-xs">| veryhard</code> or <code className="font-mono text-xs">| icebreaker</code> after it to set how hard it is.</p>
            <textarea value={pasteText} onChange={e => setPasteText(e.target.value)} aria-label="Cards to add" placeholder={'Dancing\nRiding a bike | hard\nThe concept of time | veryhard'} className="input" rows={5} />
            <div className="mt-2 flex flex-wrap items-center gap-x-5 gap-y-2">
              <label className="flex items-center gap-2">Others are
                <select value={pasteDifficulty} onChange={e => setPasteDifficulty(Number(e.target.value))} className="input !w-32">
                  {DIFFICULTIES.map(d => <option key={d.value} value={d.value}>{d.label.toLowerCase()}</option>)}
                </select>
              </label>
              <label className="flex items-center gap-2"><input type="checkbox" checked={pasteReplace} onChange={e => setPasteReplace(e.target.checked)} /> Replace the cards in the list</label>
              <button type="button" onClick={runImport} disabled={!pasteText.trim()} className="btn-secondary sm:ml-auto">{pasteReplace ? 'Replace and save' : 'Add and save'}</button>
            </div>
          </div>
          <div className="flex justify-end gap-2 border-t border-ink-800 pt-3">
            <button type="button" onClick={onRemove} className="btn-warn">Delete list…</button>
            <button type="button" onClick={onSave} className="btn-primary">Save list</button>
          </div>
        </div>
      )}
    </section>
  );
}
