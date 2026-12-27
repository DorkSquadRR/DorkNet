import { useEffect, useRef, useState } from 'react';
import { api, get } from '../lib/api';
import { imageCdnUrl } from '../lib/types';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { useToast } from '../components/Toast';
import { Plus } from '../components/Icons';

interface LoadingScreenTip {
  id?: number;
  title: string;
  message: string;
  imageName: string;
  context: number;
  platformMask: number;
  roomNamesCsv: string;
  sortOrder: number;
  isActive: boolean;
}

function blankTip(): LoadingScreenTip {
  return {
    title: '',
    message: '',
    imageName: '',
    context: 0,
    platformMask: -1,
    roomNamesCsv: '',
    sortOrder: 0,
    isActive: true,
  };
}

export function LoadingTips() {
  const [tips, setTips] = useState<LoadingScreenTip[] | null>(null);
  // As the server last had them, to tell which tips have unsaved edits.
  const [saved, setSaved] = useState<Record<number, string>>({});
  const [err, setErr] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<number | null>(null);
  const toast = useToast();

  const load = () => {
    get<LoadingScreenTip[]>('/loadingscreentips')
      .then(list => { setTips(list); setSaved(Object.fromEntries(list.map(t => [t.id, JSON.stringify(t)]))); setErr(null); })
      .catch(e => setErr((e as Error).message));
  };
  useEffect(load, []);

  const update = (idx: number, next: LoadingScreenTip) => {
    if (!tips) return;
    const copy = tips.slice();
    copy[idx] = next;
    setTips(copy);
  };

  const removeLocal = (idx: number) => {
    if (!tips) return;
    setTips(tips.filter((_, i) => i !== idx));
  };

  // Stays here until it is saved, so players never get an empty tip.
  const addNew = () => setTips([blankTip(), ...(tips ?? [])]);

  const save = async (idx: number) => {
    if (!tips) return;
    const t = tips[idx];
    try {
      const now = await api<LoadingScreenTip>(t.id ? `/loadingscreentips/${t.id}` : '/loadingscreentips', { method: t.id ? 'PUT' : 'POST', body: t });
      setTips(list => list && list.map(x => (x === t ? now : x)));
      setSaved(s => ({ ...s, [now.id!]: JSON.stringify(now) }));
      toast.push(`Saved “${now.title || 'untitled'}”.`, 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  const remove = async (idx: number) => {
    if (!tips) return;
    const t = tips[idx];
    try {
      if (t.id) await api(`/loadingscreentips/${t.id}`, { method: 'DELETE' });
      removeLocal(idx);
      toast.push('Tip deleted.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  return (
    <div>
      <PageHeader
        title="Loading tips"
        blurb="Shown on the loading screen. Changes reach players the next time they load a room."
        actions={<button type="button" onClick={addNew} className="btn-primary" disabled={!tips}><Plus /> Add a tip</button>}
      />
      {err && <LoadError what="the tips" error={err} onRetry={load} className="mb-3.5" />}
      {tips === null && !err && <Loading what="tips" />}
      {tips?.length === 0 && <div className="card"><Empty title="No tips yet" blurb="Players see a plain loading screen." /></div>}

      {tips && (
        <div className="grid gap-3.5">
          {tips.map((t, i) => (
            <TipEditor
              key={t.id ?? `new-${i}`}
              tip={t}
              changed={!t.id || saved[t.id] !== JSON.stringify(t)}
              onChange={next => update(i, next)}
              onSave={() => save(i)}
              onRemove={() => (t.id ? setDeleting(i) : removeLocal(i))}
            />
          ))}
        </div>
      )}
      <Confirm
        open={deleting !== null}
        onClose={() => setDeleting(null)}
        title="Delete this tip"
        body={<>“{deleting !== null && tips?.[deleting]?.title || 'Untitled'}” is gone for good. To only hide it, turn off “Show this tip”.</>}
        confirmLabel="Delete tip"
        destructive
        onConfirm={() => remove(deleting!)}
      />
    </div>
  );
}

function TipEditor({
  tip,
  changed,
  onChange,
  onSave,
  onRemove,
}: {
  tip: LoadingScreenTip;
  changed: boolean;
  onChange: (next: LoadingScreenTip) => void;
  onSave: () => void;
  onRemove: () => void;
}) {
  const toast = useToast();
  const fileInput = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState(false);

  const handleFile = async (file: File) => {
    if (!file.type.startsWith('image/')) {
      toast.push('Choose a picture.', 'error');
      return;
    }
    setUploading(true);
    try {
      const fd = new FormData();
      fd.append('file', file);
      const res = await api<{ imageName: string; imageUrl: string; bytes: number; reused: boolean }>(
        '/loadingscreentips/upload',
        { method: 'POST', formData: fd, timeoutMs: 60_000 },
      );
      onChange({ ...tip, imageName: res.imageName });
      toast.push('Picture added. Save the tip to keep it.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setUploading(false);
      if (fileInput.current) fileInput.current.value = '';
    }
  };

  const preview = imageCdnUrl(tip.imageName, 'width=160&sig=p1');

  return (
    <section className="card p-4 sm:px-[18px]" aria-label={tip.title || 'New tip'}>
      <div className="flex flex-col gap-4 sm:flex-row">
        <div className="shrink-0">
          <button type="button" onClick={() => fileInput.current?.click()} disabled={uploading} className="flex size-28 items-center justify-center overflow-hidden rounded-md bg-ink-850 text-[13px] text-ink-400 hover:text-ink-50">
            {preview ? <img src={preview} className="size-full object-cover" alt="Picture of this tip. Choose another." /> : uploading ? 'Uploading…' : 'Add a picture'}
          </button>
          {tip.imageName && <button type="button" onClick={() => onChange({ ...tip, imageName: '' })} className="link mt-1.5 !text-[13px]">Remove picture</button>}
          <input ref={fileInput} type="file" accept="image/*" className="hidden" aria-label="Picture" onChange={e => { const f = e.target.files?.[0]; if (f) handleFile(f); }} />
        </div>
        <div className="grid min-w-0 flex-1 gap-3">
          <label className="block">
            <span className="label mb-1 block">Title</span>
            <input value={tip.title} onChange={e => onChange({ ...tip, title: e.target.value })} className="input" maxLength={128} />
          </label>
          <label className="block">
            <span className="label mb-1 block">Text</span>
            <textarea value={tip.message} onChange={e => onChange({ ...tip, message: e.target.value })} className="input" rows={2} maxLength={512} />
          </label>
          <label className="block">
            <span className="label mb-1 block">Only while loading these rooms (optional)</span>
            <input value={tip.roomNamesCsv} onChange={e => onChange({ ...tip, roomNamesCsv: e.target.value })} placeholder="DormRoom,MakerRoom" className="input" />
          </label>
          <details>
            <summary className="link w-fit cursor-pointer">More options</summary>
            <div className="mt-3 grid gap-3 sm:grid-cols-3">
              {([['sortOrder', 'Order', 0], ['context', 'Context number', 0], ['platformMask', 'Platform mask', -1]] as const).map(([key, label, fallback]) => (
                <label key={key} className="block">
                  <span className="label mb-1 block">{label}</span>
                  <input type="number" value={tip[key]} onChange={e => { const n = parseInt(e.target.value, 10); onChange({ ...tip, [key]: Number.isNaN(n) ? fallback : n }); }} className="input" />
                </label>
              ))}
            </div>
          </details>
        </div>
      </div>
      <div className="mt-4 flex flex-wrap items-center gap-2 border-t border-ink-800 pt-3">
        <label className="mr-auto flex items-center gap-2"><input type="checkbox" checked={tip.isActive} onChange={e => onChange({ ...tip, isActive: e.target.checked })} /> Show this tip</label>
        {changed && <span className="mr-1 text-[13px] text-ink-400">Not saved yet</span>}
        <button type="button" onClick={onRemove} className="btn-warn">{tip.id ? 'Delete…' : 'Discard'}</button>
        <button type="button" onClick={onSave} className="btn-primary" disabled={!changed || uploading}>Save</button>
      </div>
    </section>
  );
}
