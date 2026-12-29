import { useMemo, useRef, useState } from 'react';
import { api, ApiError } from '../lib/api';
import type { Room } from '../lib/types';
import { plural } from '../lib/ops';
import { useLive } from '../lib/useLive';
import { Trash } from '../components/Icons';
import { PageHeader } from '../components/PageHeader';
import { Panel } from '../components/Panel';
import { PlayerChoice } from '../components/PlayerChoice';
import type { PickedPlayer } from '../components/PlayerPicker';
import { useToast } from '../components/Toast';

// Extracts the file's parent folder name from a webkitRelativePath
// like "YarrHarrHeist/Lobby/abc.room" to "Lobby". Mirrors the C# helper
// in AdminController.ImportRoom so the preview matches what the server
// will actually use.
function extractScene(relPath: string): string {
  const parts = relPath.replace(/\\/g, '/').split('/').filter(Boolean);
  return parts.length >= 2 ? parts[parts.length - 2] : '';
}

interface FilePick {
  file: File;
  scene: string;
}

export function LegacyImportRoom() {
  const { data: rooms } = useLive<Room[]>('/rooms');

  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [entryScene, setEntryScene] = useState('');
  const [owner, setOwner] = useState<PickedPlayer | null>(null);
  const ownerId = owner?.id ?? null;
  const [picks, setPicks] = useState<FilePick[]>([]);
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<string | null>(null);
  const folderRef = useRef<HTMLInputElement>(null);
  const filesRef = useRef<HTMLInputElement>(null);
  const toast = useToast();

  const distinctScenes = useMemo(() => Array.from(new Set(picks.map(p => p.scene))).filter(Boolean), [picks]);

  const onFolder = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files ?? []);
    setPicks(files
      .filter(f => f.name.endsWith('.room'))
      .map(f => {
        // webkitRelativePath is in lib.dom.d.ts as a non-empty string when
        // the file was picked via <input webkitdirectory>; otherwise "".
        const rel = f.webkitRelativePath ?? '';
        return { file: f, scene: extractScene(rel) || extractScene(f.name) };
      })
    );
  };

  const onFiles = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files ?? []);
    setPicks(prev => [
      ...prev,
      ...files.filter(f => f.name.endsWith('.room'))
            .map(f => ({ file: f, scene: '' })),
    ]);
  };

  const updateScene = (idx: number, scene: string) => {
    setPicks(prev => prev.map((p, i) => i === idx ? { ...p, scene } : p));
  };

  const removeFile = (idx: number) => {
    setPicks(prev => prev.filter((_, i) => i !== idx));
  };

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!name.trim() || !ownerId || picks.length === 0) return;
    if (picks.some(p => !p.scene.trim())) {
      toast.push('Every file needs a sub-room name.', 'error');
      return;
    }
    setBusy(true);
    setResult(null);
    const fd = new FormData();
    fd.append('name', name.trim());
    fd.append('description', description.trim());
    fd.append('entryScene', entryScene.trim());
    fd.append('creatorPlayerId', String(ownerId));
    for (const p of picks) {
      fd.append('files', p.file, p.file.name);
      fd.append('scenePaths', p.scene);
    }
    try {
      const res = await api<{
        roomId: number; roomName: string; sceneCount: number; entryScene: string;
        normalizedSceneCount: number; htrMirrorStarted: boolean;
      }>('/rooms/import', { method: 'POST', formData: fd, timeoutMs: 600_000 });
      setResult(`${res.roomName} is imported as room #${res.roomId} with ${plural(res.sceneCount, 'sub-room')}. Players start in ${res.entryScene}. Its sound files are being fetched now.`);
      toast.push('Room imported.', 'success');
      setName(''); setDescription(''); setEntryScene(''); setPicks([]);
      if (folderRef.current) folderRef.current.value = '';
      if (filesRef.current) filesRef.current.value = '';
    } catch (e) {
      const msg = e instanceof ApiError ? e.message : (e as Error).message;
      setResult(`Failed: ${msg}`);
      toast.push(msg, 'error');
    } finally {
      setBusy(false);
    }
  };

  // ── .htr re-mirror ────────────────────────────────────────────────
  const [mirrorRoomId, setMirrorRoomId] = useState<number | ''>('');
  const [mirrorResult, setMirrorResult] = useState<string | null>(null);
  const [mirrorBusy, setMirrorBusy] = useState(false);

  const runMirror = async () => {
    if (!mirrorRoomId) return;
    setMirrorBusy(true);
    setMirrorResult(null);
    try {
      const res = await api<{ uniqueRefs: number; downloaded: number; alreadyMirrored: number }>(
        `/rooms/${mirrorRoomId}/mirror-htr`, { method: 'POST', timeoutMs: 600_000 }
      );
      setMirrorResult(`The room uses ${plural(res.uniqueRefs, 'sound file')}: ${res.downloaded} fetched now, ${res.alreadyMirrored} already here.`);
      toast.push('Sound files fetched.', 'success');
    } catch (e) {
      const msg = (e as Error).message;
      setMirrorResult(msg);
      toast.push(msg, 'error');
    } finally {
      setMirrorBusy(false);
    }
  };

  return (
    <div>
      <PageHeader
        title="Import loose files"
        blurb="Makes one room out of separate .room files. For a .zip export, use Import a room."
      />

      <form onSubmit={submit} className="card space-y-4 p-4 sm:px-[18px]">
        <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
          <Field label="Room name">
            <input value={name} onChange={e => setName(e.target.value)} required className="input" placeholder="YarrHarrHeist" />
          </Field>
          <Field label="First sub-room (optional)">
            <input value={entryScene} onChange={e => setEntryScene(e.target.value)} className="input" placeholder="Lobby" />
          </Field>
        </div>
        <Field label="Description">
          <input value={description} onChange={e => setDescription(e.target.value)} className="input" placeholder="Imported from archive" />
        </Field>
        <PlayerChoice label="Who owns it?" value={owner} onChange={setOwner} disabled={busy} />

        <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
          <Field label="A folder, with one folder inside for each sub-room">
            <input
              ref={folderRef}
              type="file"
              multiple
              // @ts-expect-error — webkitdirectory is non-standard but supported by Chromium + Firefox
              webkitdirectory=""
              directory=""
              onChange={onFolder}
              className="input file:mr-2 file:rounded-md file:border-0 file:bg-ink-800 file:px-2.5 file:py-1 file:text-[13px] file:text-ink-100 file:cursor-pointer"
            />
          </Field>
          <Field label="Or separate .room files">
            <input
              ref={filesRef}
              type="file"
              multiple
              accept=".room"
              onChange={onFiles}
              className="input file:mr-2 file:rounded-md file:border-0 file:bg-ink-800 file:px-2.5 file:py-1 file:text-[13px] file:text-ink-100 file:cursor-pointer"
            />
          </Field>
        </div>

        {picks.length > 0 && (
          <div className="rounded-md border border-ink-800 p-3">
            <div className="mb-2 text-[13px] text-ink-400">
              {picks.length} file{picks.length === 1 ? '' : 's'}, {distinctScenes.length} sub-room{distinctScenes.length === 1 ? '' : 's'} ({distinctScenes.join(', ') || 'none'})
            </div>
            <div className="table-scroll -mx-3"><table className="data">
              <thead>
                <tr><th>Sub-room</th><th>File</th><th className="num">Size</th><th><span className="sr-only">Remove</span></th></tr>
              </thead>
              <tbody>
                {picks.map((p, i) => (
                  <tr key={i}>
                    <td><input aria-label={`Sub-room for ${p.file.name}`} value={p.scene} onChange={e => updateScene(i, e.target.value)} className="input min-w-32" /></td>
                    <td className="font-mono text-xs">{p.file.name}</td>
                    <td className="num whitespace-nowrap">{Math.ceil(p.file.size / 1024).toLocaleString()} KB</td>
                    <td className="num"><button type="button" onClick={() => removeFile(i)} className="btn-ghost !px-2" aria-label={`Remove ${p.file.name}`}><Trash /></button></td>
                  </tr>
                ))}
              </tbody>
            </table></div>
          </div>
        )}

        <div className="flex justify-end">
          <button disabled={busy || !name.trim() || !ownerId || picks.length === 0} className="btn-primary">
            {busy ? 'Uploading…' : picks.length ? `Import ${plural(picks.length, 'file')}` : 'Import'}
          </button>
        </div>

        {result && <div role="status" className="whitespace-pre-wrap">{result}</div>}
      </form>

      <Panel title="Fetch missing sound files" className="mt-3.5">
        <p className="-mt-2 mb-3 text-[13px] text-ink-400">Looks for Holotar and AudioSampler recordings a room uses that this server doesn't have yet.</p>
        <div className="flex flex-wrap items-end gap-2">
          <Field label="Room">
            <select value={mirrorRoomId} onChange={e => setMirrorRoomId(e.target.value ? parseInt(e.target.value) : '')} className="input min-w-60">
              <option value="">Choose a room</option>
              {(rooms ?? []).map(r => <option key={r.id} value={r.id}>{r.name}, #{r.id}</option>)}
            </select>
          </Field>
          <button type="button" onClick={runMirror} disabled={mirrorBusy || !mirrorRoomId} className="btn-secondary">
            {mirrorBusy ? 'Fetching…' : 'Fetch'}
          </button>
        </div>
        {mirrorResult && <p role="status" className="mt-3">{mirrorResult}</p>}
      </Panel>
    </div>
  );
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="flex flex-col gap-1">
      <span className="label">{label}</span>
      {children}
    </label>
  );
}
