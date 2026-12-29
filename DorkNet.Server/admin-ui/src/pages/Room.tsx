import { useEffect, useId, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { api, post } from '../lib/api';
import { announceChange, useChanges } from '../lib/changes';
import { absoluteTime, num, relativeTime, shortDate } from '../lib/format';
import { plural } from '../lib/ops';
import { RoomPicture } from '../components/RoomPicture';
import type { Instance, RoomDetail, RoomRoleGrant } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { LiveRoomsTable } from '../components/LiveRooms';
import { Modal } from '../components/Modal';
import { Loading, LoadError, Panel } from '../components/Panel';
import { PlayerCell } from '../components/PlayerAvatar';
import { PlayerPicker, type PickedPlayer } from '../components/PlayerPicker';
import { PurgeRoomDialog } from '../components/PurgeRoom';
import { SwitchRow } from '../components/settings/Fields';
import { TabPanel, Tabs, useTabParam } from '../components/Tabs';
import { useToast } from '../components/Toast';

// Everything about one room: what players see, who runs it, who is inside,
// its sub-rooms, scores and visitors.

type Tab = 'general' | 'roles' | 'subrooms' | 'instances' | 'leaderboards' | 'visitors' | 'danger';

const roomTabs = [
  { key: 'general', label: 'Details' },
  { key: 'roles', label: 'Owner and helpers' },
  { key: 'subrooms', label: 'Sub-rooms' },
  { key: 'instances', label: 'Live now' },
  { key: 'leaderboards', label: 'Leaderboards' },
  { key: 'visitors', label: 'Visitors' },
  { key: 'danger', label: 'Archive or delete' },
] as const;

const ROLE_LABEL: Record<0 | 1 | 2, string> = {
  0: 'Co-owner',
  1: 'Moderator',
  2: 'Host',
};

const ACCESSIBILITY: Record<number, string> = {
  0: 'Private',
  1: 'Public',
  2: 'Friends only',
};

export function Room() {
  const { id } = useParams<{ id: string }>();
  const roomId = Number(id);
  return Number.isSafeInteger(roomId) && roomId > 0
    ? <RoomPage key={roomId} roomId={roomId} />
    : <Empty title="No such room" cta={<Link to="/rooms" className="btn-secondary">All rooms</Link>} />;
}

function RoomPage({ roomId }: { roomId: number }) {
  const navigate = useNavigate();
  const { data: room, error, refresh } = useLive<RoomDetail>(`/rooms/${roomId}`);
  useChanges(refresh);
  const [tab, setTab] = useTabParam<Tab>('general', roomTabs.map(t => t.key));
  const idBase = useId();
  return (
    <div>
      <nav aria-label="Where you are" className="mb-2.5 text-[13px] text-ink-400"><Link to="/rooms" className="link">All rooms</Link><span className="mx-2">/</span>{room?.name ?? `#${roomId}`}</nav>
      {error && <LoadError what="this room" error={error} onRetry={refresh} className="mb-3.5" />}
      {!room && !error && <Loading what="this room" />}
      {room && (
        <>
          <RoomHeader room={room} />
          <Tabs label="Room sections" tabs={roomTabs} active={tab} onChange={setTab} idBase={idBase} />
          <TabPanel idBase={idBase} active={tab}>
            {tab === 'general' && <GeneralTab room={room} onSaved={refresh} />}
            {tab === 'roles' && <RolesTab room={room} onChanged={refresh} />}
            {tab === 'subrooms' && <SubRoomsTab roomId={room.id} roomCapacity={room.maxCapacity} />}
            {tab === 'instances' && <LiveTab roomId={room.id} />}
            {tab === 'leaderboards' && <LeaderboardsTab roomId={room.id} />}
            {tab === 'visitors' && <VisitorsTab roomId={room.id} />}
            {tab === 'danger' && <DangerTab room={room} onDeleted={() => navigate('/rooms', { replace: true })} />}
          </TabPanel>
        </>
      )}
    </div>
  );
}

function RoomHeader({ room }: { room: RoomDetail }) {
  const tags = room.tagsCsv.split(',').map(s => s.trim()).filter(Boolean);
  const kind = room.isDormRoom ? 'Dorm' : room.owner.id === 1 ? 'Rec Room original' : 'Made by a player';
  return (
    <section aria-label="Room" className="card mb-3 flex flex-wrap items-start gap-x-[18px] gap-y-3 px-4 py-4 sm:px-[18px]">
      <RoomPicture name={room.imageName} width={264} className="h-[84px] w-[132px] rounded-md" />
      <div className="min-w-0 flex-1 basis-64">
        <h1 className="!text-[26px]">{room.name}</h1>
        <div className="mt-0.5 text-ink-400">
          {kind}{room.owner.id !== 1 && <>, owned by <Link to={`/players/${room.owner.id}`} className="font-medium text-ink-50 hover:underline">{room.owner.displayName || room.owner.username || `#${room.owner.id}`}</Link></>}. {ACCESSIBILITY[room.accessibility] ?? `Access ${room.accessibility}`}.
          {room.state === 1 && <span className="badge-junior ml-2">Archived</span>}
        </div>
        {tags.length > 0 && <div className="mt-2 flex flex-wrap gap-1.5">{tags.map(t => <span key={t} className="badge-neutral">#{t}</span>)}</div>}
      </div>
      <dl className="grid grid-cols-3 gap-x-6 gap-y-1.5 text-[13px]">
        {([['Visits', num(room.visitCount)], ['Visitors', num(room.visitorCount)], ['Cheers', num(room.cheerCount)], ['Room number', room.id], ['Made', shortDate(room.createdAt)], ['Changed', shortDate(room.updatedAt)]] as const).map(([label, value]) => (
          <div key={label}><dt className="text-ink-400">{label}</dt><dd className="font-semibold">{value}</dd></div>
        ))}
      </dl>
    </section>
  );
}

// ── General tab — name/desc/image/access/cloning/tags/hot ──────────────

function GeneralTab({ room, onSaved }: { room: RoomDetail; onSaved: () => void }) {
  const toast = useToast();
  const [description, setDescription] = useState(room.description);
  const [accessibility, setAccessibility] = useState(room.accessibility);
  const [cloningAllowed, setCloningAllowed] = useState(room.cloningAllowed);
  const [isAGRoom, setIsAGRoom] = useState(room.isAGRoom);
  const [tagsCsv, setTagsCsv] = useState(room.tagsCsv);
  const [hotScore, setHotScore] = useState(String(room.hotScore));
  const [imageName, setImageName] = useState(room.imageName);
  const [maxCapacity, setMaxCapacity] = useState(String(room.maxCapacity ?? 8));
  const [busy, setBusy] = useState(false);

  // Re-sync local state if a refresh brings new server values in.
  useEffect(() => {
    setDescription(room.description);
    setAccessibility(room.accessibility);
    setCloningAllowed(room.cloningAllowed);
    setIsAGRoom(room.isAGRoom);
    setTagsCsv(room.tagsCsv);
    setHotScore(String(room.hotScore));
    setImageName(room.imageName);
    setMaxCapacity(String(room.maxCapacity ?? 8));
  }, [room.id, room.updatedAt]);

  const save = async () => {
    setBusy(true);
    try {
      const hot = Number(hotScore);
      const cap = parseInt(maxCapacity, 10);
      await api(`/rooms/${room.id}/props`, {
        method: 'POST',
        body: {
          Description: description,
          Accessibility: accessibility,
          CloningAllowed: cloningAllowed,
          IsAGRoom: isAGRoom,
          TagsCsv: tagsCsv,
          HotScore: Number.isFinite(hot) ? hot : undefined,
          ImageName: imageName,
          MaxCapacity: Number.isFinite(cap) ? cap : undefined,
        },
      });
      toast.push(`${room.name} is saved.`, 'success');
      onSaved();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  const field = (label: string, input: React.ReactNode, hint?: string) => (
    <label className="block"><span className="label mb-1 block">{label}</span>{input}{hint && <span className="mt-1 block text-[13px] text-ink-400">{hint}</span>}</label>
  );
  return (
    <form onSubmit={e => { e.preventDefault(); void save(); }} className="card max-w-[880px] space-y-4 p-4 sm:px-[18px]">
      {field('Description', <textarea value={description} onChange={e => setDescription(e.target.value)} className="input min-h-[80px]" maxLength={2000} />)}
      <div className="grid gap-4 sm:grid-cols-2">
        {field('Who can join', (
          <select value={accessibility} onChange={e => setAccessibility(Number(e.target.value))} className="input">
            {Object.entries(ACCESSIBILITY).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select>
        ))}
        {field('Players that fit', <input type="number" min={1} max={80} value={maxCapacity} onChange={e => setMaxCapacity(e.target.value)} className="input" />, '1 to 80. Each sub-room has its own limit too.')}
        {field('Tags', <input value={tagsCsv} onChange={e => setTagsCsv(e.target.value)} placeholder="featured,recroomoriginal" className="input" />, 'With commas between them.')}
        {field('Hot score', <input type="number" step="0.1" value={hotScore} onChange={e => setHotScore(e.target.value)} className="input" />, 'Higher shows earlier in the Hot list.')}
        {field('Picture file', <input value={imageName} onChange={e => setImageName(e.target.value)} placeholder="img_p1_xxxxxxxxxxxx.jpg" className="input font-mono text-xs" />)}
      </div>
      <div className="divide-y divide-ink-800 border-y border-ink-800">
        <SwitchRow title="Players can copy this room" checked={cloningAllowed} onChange={setCloningAllowed} />
        <SwitchRow title="Rec Room original" hint="The game loads its built-in version of the room and its own rules about building there. Turn it off to treat a copy of an original as an ordinary room." code="IsRRO" checked={isAGRoom} onChange={setIsAGRoom} />
      </div>
      <button type="submit" disabled={busy} className="btn-primary">{busy ? 'Saving…' : 'Save'}</button>
    </form>
  );
}

// ── Roles tab — owner + co-owners + mods + hosts ────────────────────────

function RolesTab({ room, onChanged }: { room: RoomDetail; onChanged: () => void }) {
  const toast = useToast();
  const [addingRole, setAddingRole] = useState<0 | 1 | 2 | null>(null);
  const [transferOpen, setTransferOpen] = useState(false);

  const byRole = useMemo(() => {
    const out: Record<0 | 1 | 2, RoomRoleGrant[]> = { 0: [], 1: [], 2: [] };
    for (const r of room.roles) out[r.role].push(r);
    return out;
  }, [room.roles]);

  const remove = async (g: RoomRoleGrant) => {
    try {
      await api(`/rooms/${room.id}/roles/${g.playerId}/${g.role}`, { method: 'DELETE' });
      toast.push(`${g.player.displayName || g.player.username} is no longer a ${ROLE_LABEL[g.role].toLowerCase()}.`, 'success');
      onChanged();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  return (
    <div className="grid max-w-[880px] gap-3.5">
      <Panel title="Owner" aside={<button type="button" onClick={() => setTransferOpen(true)} className="btn-secondary btn-sm">Give to someone else…</button>}>
        <PlayerCell id={room.owner.id} username={room.owner.username} name={room.owner.displayName || room.owner.username} image={room.owner.profileImageName} />
      </Panel>
      {([0, 1, 2] as const).map(role => (
        <Panel key={role} title={`${ROLE_LABEL[role]}s`} aside={<button type="button" onClick={() => setAddingRole(role)} className="btn-secondary btn-sm">Add…</button>}>
          {byRole[role].length === 0 && <p className="text-ink-400">None.</p>}
          <ul className="divide-y divide-ink-800">
            {byRole[role].map(g => (
              <li key={g.id} className="flex items-center justify-between gap-3 py-2">
                <PlayerCell id={g.player.id} username={g.player.username} name={g.player.displayName || g.player.username} image={g.player.profileImageName} note={`since ${shortDate(g.grantedAt)}`} />
                <span className="flex items-center gap-2">
                  {!g.accepted && <span className="badge-neutral">Invited</span>}
                  <button type="button" onClick={() => remove(g)} className="btn-secondary btn-sm" aria-label={`Remove ${g.player.username} as ${ROLE_LABEL[role].toLowerCase()}`}>Remove</button>
                </span>
              </li>
            ))}
          </ul>
        </Panel>
      ))}
      {addingRole !== null && <AddRoleDialog roomId={room.id} role={addingRole} onClose={() => setAddingRole(null)} onAdded={onChanged} />}
      {transferOpen && <TransferDialog room={room} onClose={() => setTransferOpen(false)} onDone={onChanged} />}
    </div>
  );
}

function AddRoleDialog({ roomId, role, onClose, onAdded }: { roomId: number; role: 0 | 1 | 2; onClose: () => void; onAdded: () => void }) {
  const toast = useToast();
  const [player, setPlayer] = useState<PickedPlayer | null>(null);
  const [accepted, setAccepted] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const add = async () => {
    setBusy(true);
    setError(null);
    try {
      await post(`/rooms/${roomId}/roles`, { PlayerId: player!.id, Role: role, Accepted: accepted });
      toast.push(`${player!.name} is ${accepted ? '' : 'invited as '}a ${ROLE_LABEL[role].toLowerCase()} now.`, 'success');
      onAdded();
      onClose();
    } catch (e) {
      setError((e as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal title={`Add a ${ROLE_LABEL[role].toLowerCase()}`} open onClose={onClose} busy={busy} size="sm" footer={<>
      <button type="button" onClick={onClose} className="btn-secondary" disabled={busy}>Cancel</button>
      <button type="button" onClick={add} className="btn-primary" disabled={busy || !player}>{busy ? 'Adding…' : 'Add'}</button>
    </>}>
      <div className="min-h-[220px] space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <Chosen player={player} onChange={setPlayer} label="Who?" />
        <label className="flex items-start gap-2.5"><input type="checkbox" className="mt-0.5" checked={!accepted} onChange={e => setAccepted(!e.target.checked)} /> <span>Only invite them<span className="block text-[13px] text-ink-400">They have to accept in the game first.</span></span></label>
      </div>
    </Modal>
  );
}

function Chosen({ player, onChange, label }: { player: PickedPlayer | null; onChange: (p: PickedPlayer | null) => void; label: string }) {
  return (
    <div>
      <span className="label mb-1 block">{label}</span>
      {player
        ? <div className="flex items-center justify-between gap-3"><PlayerCell id={player.id} username={player.username} name={player.name} image={player.image} /><button type="button" className="btn-secondary btn-sm" onClick={() => onChange(null)}>Choose another</button></div>
        : <PlayerPicker label={label} autoFocus onPick={onChange} />}
    </div>
  );
}

function TransferDialog({ room, onClose, onDone }: { room: RoomDetail; onClose: () => void; onDone: () => void }) {
  const toast = useToast();
  const [player, setPlayer] = useState<PickedPlayer | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const transfer = async () => {
    setBusy(true);
    setError(null);
    try {
      await post(`/rooms/${room.id}/owner`, { NewCreatorPlayerId: player!.id });
      toast.push(`${player!.name} owns ${room.name} now.`, 'success');
      onDone();
      onClose();
    } catch (e) {
      setError((e as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal title={`Give ${room.name} to someone else`} open onClose={onClose} busy={busy} size="sm" footer={<>
      <button type="button" onClick={onClose} className="btn-secondary" disabled={busy}>Cancel</button>
      <button type="button" onClick={transfer} className="btn-danger" disabled={busy || !player || name !== room.name}>{busy ? 'Working…' : 'Change the owner'}</button>
    </>}>
      <div className="min-h-[220px] space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <Chosen player={player} onChange={setPlayer} label="New owner" />
        <p className="text-ink-200">{room.owner.displayName || room.owner.username} stays on as a co-owner.</p>
        <label className="block"><span className="label mb-1 block">Type <b>{room.name}</b> to confirm</span><input value={name} onChange={e => setName(e.target.value)} className="input" autoComplete="off" spellCheck={false} /></label>
      </div>
    </Modal>
  );
}

// ── Sub-rooms ────────────────────────────────────────────────────────

interface SubRoom {
  id: string;
  subRoomId: number;
  name: string;
  maxPlayers: number;
  canMatchmakeInto: boolean;
  isSandbox: boolean;
  dataBlobName: string;
  /** What the client is actually told to download: scene blob, else room
   *  blob, else synthetic default — or '' for a baked Rec Room Original
   *  with no blob enabled (scene geometry only, no Maker Pen / chips). */
  effectiveBlobName: string;
  isBakedOriginal: boolean;
  /** No RoomScenes row exists yet (seeded baked originals); the entry
   *  scene is synthesised on read and created by "Enable Maker Pen blob". */
  isVirtual?: boolean;
}

// Per-sub-room player caps. Distinct from the room's own MaxCapacity, which is
// what the ROOM advertises and what matchmaking hands to
// RoomInstance.MaxCapacity — each sub-room caps itself separately, and the two
// are easy to conflate. The same value is editable in game by the room owner
// ("Max Player Count in This Subroom"); this reaches rooms an admin does not
// own.
function SubRoomsTab({ roomId, roomCapacity }: { roomId: number; roomCapacity: number }) {
  const toast = useToast();
  const { data, error, refresh } = useLive<SubRoom[]>(`/rooms/${roomId}/subrooms`);
  const [edits, setEdits] = useState<Record<number, string>>({});
  const [saving, setSaving] = useState<number | null>(null);
  const [blobBusy, setBlobBusy] = useState<number | null>(null);
  const [resetting, setResetting] = useState<SubRoom | null>(null);
  const [uploading, setUploading] = useState<SubRoom | null>(null);

  // Baked Rec Room Originals ship with no data blob, so the client never
  // runs its room-data path there (no Maker Pen, no CV2 chips, no saves).
  // "Enable" stamps the synthetic default name the CDN already answers with
  // the RRO-editable blob; "Reset" clears the pointers back to scene-only.
  // Attach a real PersistedRoomData save (any client version) to a sub-room:
  // the server rewrites it for this room (activity id, 2023 version clamp,
  // drops output log / sub-room id / unknown fields; "basics" keeps only the
  // game-role + game-rule objects and strips circuits).
  const uploadBlob = async (sub: SubRoom, file: File, uploadMode: 'full' | 'basics') => {
    setBlobBusy(sub.subRoomId);
    try {
      const fd = new FormData();
      fd.append('file', file, file.name);
      const res = await api<{ dataBlobName: string; summary: { viewsIn: number; viewsKept: number; versionIn: number; versionOut: number } }>(
        `/rooms/${roomId}/subrooms/${sub.subRoomId}/blob/upload?mode=${uploadMode}`,
        { method: 'POST', formData: fd, timeoutMs: 120000 },
      );
      toast.push(`Uploaded. ${res.summary.viewsKept} of ${res.summary.viewsIn} objects kept.`, 'success');
      refresh();
    } finally {
      setBlobBusy(null);
    }
  };

  const setBlob = async (sub: SubRoom, action: 'enable' | 'reset') => {
    const name = sub.name || `Sub-room ${sub.subRoomId}`;
    setBlobBusy(sub.subRoomId);
    try {
      await post(`/rooms/${roomId}/subrooms/${sub.subRoomId}/blob/${action}`);
      toast.push(action === 'enable' ? `Players can build in ${name} now.` : `${name} is back to the original.`, 'success');
      refresh();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBlobBusy(null);
    }
  };

  const save = async (sub: SubRoom) => {
    const raw = edits[sub.subRoomId];
    const value = Number(raw);
    if (!Number.isInteger(value) || value < 1 || value > 80) {
      toast.push('Enter a whole number from 1 to 80.', 'error');
      return;
    }
    setSaving(sub.subRoomId);
    try {
      await api(`/rooms/${roomId}/subrooms/${sub.subRoomId}/maxplayers`, {
        method: 'PUT',
        body: { MaxPlayers: value },
      });
      toast.push(`${sub.name || `Sub-room ${sub.subRoomId}`} fits ${value} players now.`, 'success');
      setEdits(prev => {
        const next = { ...prev };
        delete next[sub.subRoomId];
        return next;
      });
      refresh();
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setSaving(null);
    }
  };

  return (
    <Panel title="Sub-rooms" aside={`The room itself fits ${roomCapacity}. Each sub-room has its own limit.`} className="max-w-[1080px]">
      {error && <LoadError what="the sub-rooms" error={error} onRetry={refresh} />}
      {!data && !error && <Loading what="sub-rooms" />}
      {data?.length === 0 && <Empty title="No sub-rooms" />}
      <ul className="divide-y divide-ink-800">
        {data?.map(sub => {
          const pending = edits[sub.subRoomId];
          const dirty = pending !== undefined && Number(pending) !== sub.maxPlayers;
          const name = sub.name || `Sub-room ${sub.subRoomId}`;
          const working = blobBusy === sub.subRoomId;
          return (
            <li key={sub.id} className="flex flex-wrap items-start justify-between gap-x-6 gap-y-3 py-3.5">
              <div className="min-w-0 flex-1 basis-72">
                <div className="flex flex-wrap items-center gap-2">
                  <b>{name}</b><span className="text-[13px] text-ink-400">Number {sub.subRoomId}</span>
                  {sub.isSandbox && <span className="badge-neutral">Sandbox</span>}
                  {!sub.canMatchmakeInto && <span className="badge-junior">Only through the room</span>}
                </div>
                <div className="mt-0.5 break-all text-[13px] text-ink-400">
                  {sub.effectiveBlobName
                    ? <>Saved version <span className="font-mono text-xs">{sub.effectiveBlobName}</span></>
                    : sub.isBakedOriginal ? 'As it comes with the game: no Maker Pen, chips or saving' : 'Nothing saved yet'}
                </div>
                {sub.isBakedOriginal && (
                  <div className="mt-2.5 flex flex-wrap items-center gap-2">
                    {!sub.dataBlobName
                      ? <button type="button" onClick={() => setBlob(sub, 'enable')} disabled={working} className="btn-secondary btn-sm">{working ? 'Working…' : 'Allow building here'}</button>
                      : <button type="button" onClick={() => setResetting(sub)} disabled={working} className="btn-secondary btn-sm">Back to the original…</button>}
                    <button type="button" onClick={() => setUploading(sub)} disabled={working} className="btn-secondary btn-sm">Upload a saved version…</button>
                  </div>
                )}
              </div>
              <form className="flex items-end gap-2" onSubmit={e => { e.preventDefault(); void save(sub); }}>
                <label className="block"><span className="label mb-1 block">Players that fit</span>
                  <input type="number" min={1} max={80} value={pending ?? String(sub.maxPlayers)} onChange={e => setEdits(prev => ({ ...prev, [sub.subRoomId]: e.target.value }))} className="input !w-24" aria-label={`Players that fit in ${name}`} /></label>
                <button type="submit" disabled={!dirty || saving === sub.subRoomId || sub.isVirtual} className="btn-secondary" title={sub.isVirtual ? 'Allow building here first' : undefined}>{saving === sub.subRoomId ? 'Saving…' : 'Save'}</button>
              </form>
            </li>
          );
        })}
      </ul>
      <Confirm
        open={!!resetting}
        onClose={() => setResetting(null)}
        title={`${resetting?.name || 'Sub-room'}: back to the original`}
        body="It loads the way it comes with the game again, without what players built. Saved versions are kept and can be put back."
        confirmLabel="Use the original"
        destructive
        onConfirm={() => setBlob(resetting!, 'reset')}
      />
      {uploading && <UploadDialog name={uploading.name || `Sub-room ${uploading.subRoomId}`} onClose={() => setUploading(null)} onUpload={(file, mode) => uploadBlob(uploading, file, mode)} />}
    </Panel>
  );
}

function UploadDialog({ name, onClose, onUpload }: { name: string; onClose: () => void; onUpload: (file: File, mode: 'full' | 'basics') => Promise<void> }) {
  const [file, setFile] = useState<File | null>(null);
  const [mode, setMode] = useState<'full' | 'basics'>('basics');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const upload = async () => {
    setBusy(true);
    setError(null);
    try { await onUpload(file!, mode); onClose(); }
    catch (e) { setError((e as Error).message); setBusy(false); }
  };
  return (
    <Modal title={`Upload a saved version for ${name}`} open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="button" className="btn-primary" onClick={upload} disabled={busy || !file}>{busy ? 'Uploading…' : 'Upload'}</button>
    </>}>
      <div className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <label className="block"><span className="label mb-1 block">Save file from any version of the game</span>
          <input type="file" accept=".binpb,.room,.dat,.bin" onChange={e => setFile(e.target.files?.[0] ?? null)} className="input" /></label>
        <fieldset className="space-y-2.5">
          <legend className="label mb-1">What to keep</legend>
          {([['basics', 'Roles and game rules only', 'Safest: circuits from newer clients stop this one from loading the room.'], ['full', 'Everything', 'Every object and circuit in the file.']] as const).map(([key, label, hint]) => (
            <label key={key} className="flex items-start gap-2.5"><input type="radio" name="keep" className="mt-0.5" checked={mode === key} onChange={() => setMode(key)} /><span>{label}<span className="block text-[13px] text-ink-400">{hint}</span></span></label>
          ))}
        </fieldset>
      </div>
    </Modal>
  );
}

// ── Live now ─────────────────────────────────────────────────────────

function LiveTab({ roomId }: { roomId: number }) {
  const { data, error, refresh } = useLive<Instance[]>('/instances', 10_000);
  useChanges(refresh);
  const here = data?.filter(i => i.roomId === roomId);
  return (
    <Panel flush title="Live now" aside="Updates by itself">
      {error && <div className="px-4 pb-4"><LoadError what="who is inside" error={error} onRetry={refresh} /></div>}
      {!here && !error && <Loading what="rooms" />}
      {here?.length === 0 && <Empty title="Nobody is in this room" />}
      {here && here.length > 0 && <LiveRoomsTable rooms={here} />}
    </Panel>
  );
}

// ── Leaderboards tab — channels mapped to this room + orphan registry ──

interface RoomLeaderboardRow {
  channel: number;
  name: string;
  lowerIsBetter: boolean;
  valueFormat: string;
  entryCount: number;
  bestValue: number | null;
}

interface OrphanRow {
  roomId: number;
  channel: number;
  entryCount: number;
  lastSeen: string;
}

interface ChannelEntries {
  roomId: number;
  channel: number;
  name: string;
  lowerIsBetter: boolean;
  valueFormat: string;
  entries: Array<{
    rank: number;
    id: number;
    playerId: number;
    username: string | null;
    displayName: string | null;
    value: number;
    updatedAt: string;
  }>;
}

function formatChannelValue(v: number | null | undefined, fmt: string) {
  if (v === null || v === undefined) return '—';
  if (fmt === 'time-ms') {
    const total = v;
    const m = Math.floor(total / 60000);
    const s = Math.floor((total % 60000) / 1000);
    const ms = total % 1000;
    return `${m}:${s.toString().padStart(2, '0')}.${ms.toString().padStart(3, '0')}`;
  }
  return v.toLocaleString();
}

function LeaderboardsTab({ roomId }: { roomId: number }) {
  const toast = useToast();
  const lb = useLive<RoomLeaderboardRow[]>(`/rooms/${roomId}/leaderboards`);
  const orphans = useLive<OrphanRow[]>(`/leaderboards/orphans?roomId=${roomId}`);
  const [adding, setAdding] = useState<{ channel?: number } | null>(null);
  const [removing, setRemoving] = useState<RoomLeaderboardRow | null>(null);
  const [expanded, setExpanded] = useState<number | null>(null);
  const refresh = () => { void lb.refresh(); void orphans.refresh(); };

  return (
    <div className="grid max-w-[880px] gap-3.5">
      <Panel title="Leaderboards" aside={<button type="button" onClick={() => setAdding({})} className="btn-secondary btn-sm">Add one…</button>}>
        {lb.error && <LoadError what="the leaderboards" error={lb.error} onRetry={lb.refresh} />}
        {!lb.data && !lb.error && <Loading what="leaderboards" />}
        {lb.data?.length === 0 && <Empty title="No leaderboards yet" blurb="Add one by its channel number, or name one of the channels below." />}
        <ul className="divide-y divide-ink-800">
          {lb.data?.map(c => (
            <li key={c.channel} className="py-2.5">
              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="min-w-0">
                  <b>{c.name}</b>
                  <div className="text-[13px] text-ink-400">Channel {c.channel}, {plural(c.entryCount, 'score')}, {c.lowerIsBetter ? 'lowest wins' : 'highest wins'}. Best: {formatChannelValue(c.bestValue, c.valueFormat)}</div>
                </div>
                <span className="flex gap-1.5">
                  <button type="button" onClick={() => setExpanded(expanded === c.channel ? null : c.channel)} aria-expanded={expanded === c.channel} className="btn-secondary btn-sm">{expanded === c.channel ? 'Hide scores' : 'Show scores'}</button>
                  <button type="button" onClick={() => setRemoving(c)} className="btn-secondary btn-sm" aria-label={`Remove ${c.name}`}>Remove…</button>
                </span>
              </div>
              {expanded === c.channel && <Scores roomId={roomId} channel={c.channel} />}
            </li>
          ))}
        </ul>
      </Panel>
      <Panel title="Scores without a name">
        <p className="mb-1 text-[13px] text-ink-400">Games send scores to numbered channels. After someone plays, new channels show up here so you can name them.</p>
        {orphans.error && <LoadError what="these scores" error={orphans.error} onRetry={orphans.refresh} />}
        {orphans.data?.length === 0 && <p className="py-2 text-ink-400">None right now.</p>}
        <ul className="divide-y divide-ink-800">
          {orphans.data?.map(o => (
            <li key={o.channel} className="flex items-center justify-between gap-3 py-2.5">
              <div><b>Channel {o.channel}</b><div className="text-[13px] text-ink-400">{plural(o.entryCount, 'score')}, the last one {relativeTime(o.lastSeen)}</div></div>
              <button type="button" onClick={() => setAdding({ channel: o.channel })} className="btn-secondary btn-sm">Name it…</button>
            </li>
          ))}
        </ul>
      </Panel>
      {adding && <RegisterChannelModal roomId={roomId} initialChannel={adding.channel} onClose={() => setAdding(null)} onSaved={() => { setAdding(null); refresh(); }} />}
      <Confirm
        open={!!removing}
        onClose={() => setRemoving(null)}
        title={`Remove ${removing?.name}`}
        body="It stops showing for this room. The scores are kept, so you can add it again."
        confirmLabel="Remove"
        onConfirm={async () => {
          try { await api(`/leaderboards/meta/${removing!.channel}?roomId=${roomId}`, { method: 'DELETE' }); toast.push(`${removing!.name} is removed.`, 'success'); }
          catch (e) { toast.push((e as Error).message, 'error'); }
          refresh();
        }}
      />
    </div>
  );
}

function Scores({ roomId, channel }: { roomId: number; channel: number }) {
  const { data, error, refresh } = useLive<ChannelEntries>(`/leaderboards/${channel}?roomId=${roomId}&take=25`);
  if (error) return <LoadError what="the scores" error={error} onRetry={refresh} className="mt-2" />;
  if (!data) return <Loading what="scores" />;
  if (data.entries.length === 0) return <p className="py-3 text-ink-400">No scores yet.</p>;
  return (
    <div className="table-scroll mt-2">
      <table className="data">
        <thead><tr><th>Place</th><th>Player</th><th className="num">Score</th><th className="num">When</th></tr></thead>
        <tbody>
          {data.entries.map(e => (
            <tr key={e.id}>
              <td>{e.rank}</td>
              <td><Link to={`/players/${e.playerId}`} className="font-medium hover:underline">{e.displayName || e.username || `#${e.playerId}`}</Link></td>
              <td className="num">{formatChannelValue(e.value, data.valueFormat)}</td>
              <td className="num text-ink-400" title={absoluteTime(e.updatedAt)}>{relativeTime(e.updatedAt)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function RegisterChannelModal({ roomId, initialChannel, onClose, onSaved }: {
  roomId: number; initialChannel?: number; onClose: () => void; onSaved: () => void;
}) {
  const toast = useToast();
  const [channel, setChannel] = useState(initialChannel?.toString() ?? '');
  const [name, setName] = useState('');
  const [lowerIsBetter, setLowerIsBetter] = useState(false);
  const [valueFormat, setValueFormat] = useState<'count' | 'time-ms' | 'score'>('count');
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    const ch = Number(channel);
    if (!Number.isInteger(ch) || ch <= 0) { toast.push('Enter a channel number above 0.', 'error'); return; }
    if (!name.trim()) { toast.push('Give it a name.', 'error'); return; }
    setBusy(true);
    try {
      await api(`/leaderboards/meta`, {
        method: 'POST',
        body: { Channel: ch, RoomId: roomId, Name: name.trim(), LowerIsBetter: lowerIsBetter, ValueFormat: valueFormat },
      });
      toast.push(`${name.trim()} is added.`, 'success');
      onSaved();
    } catch (e) { toast.push((e as Error).message, 'error'); }
    finally { setBusy(false); }
  };

  return (
    <Modal
      open
      onClose={onClose}
      busy={busy}
      title={initialChannel !== undefined ? `Name channel ${initialChannel}` : 'Add a leaderboard'}
      footer={<>
        <button onClick={onClose} className="btn-ghost" disabled={busy}>Cancel</button>
        <button onClick={submit} className="btn-primary" disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
      </>}
    >
      <div className="space-y-3 text-sm">
        <label className="flex flex-col gap-1">
          <span className="label">Channel number</span>
          <input
            value={channel}
            onChange={e => setChannel(e.target.value)}
            className="input font-mono"
            placeholder="7"
            disabled={initialChannel !== undefined}
            data-autofocus={initialChannel === undefined || undefined}
          />
        </label>
        <label className="flex flex-col gap-1">
          <span className="label">Name</span>
          <input value={name} onChange={e => setName(e.target.value)} className="input" placeholder="Forest Loop" data-autofocus={initialChannel !== undefined || undefined} />
        </label>
        <label className="flex flex-col gap-1">
          <span className="label">What the scores are</span>
          <select value={valueFormat} onChange={e => setValueFormat(e.target.value as 'count' | 'time-ms' | 'score')} className="input">
            <option value="count">A count, such as wins</option>
            <option value="time-ms">A time</option>
            <option value="score">Points</option>
          </select>
        </label>
        <label className="flex items-center gap-2 text-xs">
          <input type="checkbox" checked={lowerIsBetter} onChange={e => setLowerIsBetter(e.target.checked)} />
          <span>The lowest wins, as in a race</span>
        </label>
      </div>
    </Modal>
  );
}

// ── Visitors tab — recent unique visitors w/ visit counts ───────────────

interface VisitorRow {
  playerId: number;
  username: string;
  displayName: string;
  visitCount: number;
  firstVisitAt: string;
  lastVisitAt: string;
}

function VisitorsTab({ roomId }: { roomId: number }) {
  const { data, error, refresh } = useLive<VisitorRow[]>(`/rooms/${roomId}/visitors`, 30_000);
  return (
    <Panel flush title="Latest visitors" className="max-w-[880px]">
      {error && <div className="px-4 pb-4"><LoadError what="the visitors" error={error} onRetry={refresh} /></div>}
      {!data && !error && <Loading what="visitors" />}
      {data?.length === 0 && <Empty title="No visitors yet" />}
      {data && data.length > 0 && (
        <div className="table-scroll">
          <table className="data min-w-[520px]">
            <thead><tr><th>Player</th><th className="num">Visits</th><th className="num">First</th><th className="num">Latest</th></tr></thead>
            <tbody>
              {data.map(v => (
                <tr key={v.playerId} className="table-row-hover">
                  <td><PlayerCell id={v.playerId} username={v.username} name={v.displayName || v.username} /></td>
                  <td className="num">{num(v.visitCount)}</td>
                  <td className="num">{shortDate(v.firstVisitAt)}</td>
                  <td className="num" title={absoluteTime(v.lastVisitAt)}>{relativeTime(v.lastVisitAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Panel>
  );
}

// ── Archive or delete ────────────────────────────────────────────────

function DangerTab({ room, onDeleted }: { room: RoomDetail; onDeleted: () => void }) {
  const toast = useToast();
  const [archiving, setArchiving] = useState(false);
  const [purging, setPurging] = useState(false);
  const archived = room.state === 1;
  const setArchived = async (on: boolean) => {
    try {
      if (on) await api(`/rooms/${room.id}`, { method: 'DELETE', body: { Reason: 'admin' } });
      else await post(`/rooms/${room.id}/restore`);
      toast.push(on ? `${room.name} is archived.` : `${room.name} is back.`, 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
    announceChange();
  };
  return (
    <div className="grid max-w-[880px] gap-3.5">
      <Panel title={archived ? 'Restore' : 'Archive'}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <p className="min-w-0 flex-1 basis-72 text-ink-400">{archived ? "Players can't find this room. Restoring brings it back as it was." : 'Players stop finding the room. Nothing is deleted, and you can restore it here.'}</p>
          {archived
            ? <button type="button" onClick={() => setArchived(false)} className="btn-secondary">Restore</button>
            : <button type="button" onClick={() => setArchiving(true)} className="btn-warn">Archive…</button>}
        </div>
      </Panel>
      {/* The server refuses this for the originals it owns. A deleted dorm
          comes back empty the next time its player joins. */}
      {room.owner.id !== 1 && (
        <Panel title="Delete for good">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <p className="min-w-0 flex-1 basis-72 text-ink-400">{room.isDormRoom ? 'Everything in this dorm is gone. The player gets a fresh one the next time they join.' : "The room, every saved version and its picture are gone. This can't be undone."}</p>
            <button type="button" onClick={() => setPurging(true)} className="btn-warn">Delete…</button>
          </div>
        </Panel>
      )}
      <Confirm open={archiving} onClose={() => setArchiving(false)} title={`Archive ${room.name}`} body="Players won't find it any more. You can restore it here." confirmLabel="Archive" destructive onConfirm={() => setArchived(true)} />
      {purging && <PurgeRoomDialog room={room} onClose={() => setPurging(false)} onDeleted={onDeleted} />}
    </div>
  );
}
