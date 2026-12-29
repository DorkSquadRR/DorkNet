import { useState } from 'react';
import { Link } from 'react-router';
import { post } from '../lib/api';
import { announceChange } from '../lib/changes';
import { since } from '../lib/format';
import { nameOf, plural } from '../lib/ops';
import type { Instance } from '../lib/types';
import { Modal } from './Modal';
import { PlayerCell } from './PlayerAvatar';
import { PlayerPicker, type PickedPlayer } from './PlayerPicker';
import { usePlayerActions, type Target } from './PlayerActions';
import { useToast } from './Toast';

type Open = { kind: 'players' | 'close'; instanceId: string } | null;

// Rooms with players in them right now, fullest first.
export function LiveRoomsTable({ rooms, limit }: { rooms: Instance[]; limit?: number }) {
  const [open, setOpen] = useState<Open>(null);
  const sorted = [...rooms].sort((a, b) => b.participants.length - a.participants.length || a.roomName.localeCompare(b.roomName));
  const current = open && rooms.find(r => r.roomInstanceId === open.instanceId);
  return (
    <>
      <div className="table-scroll">
        <table className="data min-w-[600px]">
          <thead><tr><th>Room</th><th>Who can join</th><th>Players</th><th title="How long the player who has been there longest has stayed">Longest stay</th><th><span className="sr-only">Actions</span></th></tr></thead>
          <tbody>
            {(limit ? sorted.slice(0, limit) : sorted).map(r => (
              <tr key={r.roomInstanceId}>
                <td><Link to={`/rooms/${r.roomId}`} className="font-bold hover:underline">{r.roomName}</Link></td>
                <td>{r.isPrivate ? 'Private' : 'Public'}</td>
                <td><Occupancy inside={r.participants.length} max={r.maxCapacity} /></td>
                <td className="whitespace-nowrap">{since(r.since) ?? '—'}</td>
                <td className="num whitespace-nowrap">
                  <button type="button" className="btn-secondary btn-sm" onClick={() => setOpen({ kind: 'players', instanceId: r.roomInstanceId })}>See players</button>{' '}
                  <button type="button" className="btn-warn btn-sm" onClick={() => setOpen({ kind: 'close', instanceId: r.roomInstanceId })}>Close…</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {open?.kind === 'players' && <PlayersInside room={current ?? null} onClose={() => setOpen(null)} onCloseRoom={() => setOpen({ kind: 'close', instanceId: open.instanceId })} />}
      {open?.kind === 'close' && current && <CloseRoom room={current} onClose={() => setOpen(null)} />}
    </>
  );
}

function Occupancy({ inside, max }: { inside: number; max: number }) {
  return (
    <span className="flex items-center gap-2.5 whitespace-nowrap">
      <span className="block h-2 w-[110px] overflow-hidden rounded bg-chart-track" aria-hidden="true">
        <span className="block h-full rounded bg-chart" style={{ width: `${max > 0 ? Math.min(100, (inside / max) * 100) : 0}%` }} />
      </span>
      {inside} of {max}
    </span>
  );
}

function PlayersInside({ room, onClose, onCloseRoom }: { room: Instance | null; onClose: () => void; onCloseRoom: () => void }) {
  const act = usePlayerActions();
  const toast = useToast();
  // Into this very room, not just any copy of it.
  const bring = async (p: PickedPlayer) => {
    if (!room) return;
    try {
      await post(`/rooms/${room.roomId}/instances/${room.roomInstanceId}/pull`, { PlayerId: p.id });
      toast.push(`${p.name} is on the way to ${room.roomName}.`, 'success');
    } catch (e) {
      toast.push(`${p.name} wasn't moved: ${(e as Error).message}`, 'error');
    }
    announceChange();
  };
  if (!room) {
    return <Modal title="Room closed" open onClose={onClose} size="sm"><p>Everyone has left this room.</p></Modal>;
  }
  const targets = room.participants.map<Target>(p => ({ id: p.id, username: p.username, name: nameOf(p), online: true, roomName: room.roomName }));
  return (
    <Modal
      title={`${room.roomName}: ${plural(room.participants.length, 'player')}`}
      open
      onClose={onClose}
      footer={<>
        <button type="button" className="btn-secondary" onClick={() => act('move', targets)}>Move everyone…</button>
        <button type="button" className="btn-warn" onClick={onCloseRoom}>Close room…</button>
      </>}
    >
      <ul className="-my-2 divide-y divide-ink-800">
        {targets.map(t => (
          <li key={t.id} className="flex flex-wrap items-center justify-between gap-2 py-2.5">
            <PlayerCell id={t.id} username={t.username} name={t.name} />
            <span className="flex gap-1.5">
              <button type="button" className="btn-secondary btn-sm" onClick={() => act('move', [t])}>Move…</button>
              <button type="button" className="btn-secondary btn-sm" onClick={() => act('kick', [t])}>Kick…</button>
            </span>
          </li>
        ))}
      </ul>
      <div className="mt-5 border-t border-ink-800 pt-4">
        <span className="label mb-1 block">Bring someone in</span>
        <PlayerPicker label="Player to bring in" onPick={bring} exclude={targets.map(t => t.id)} />
        <p className="mt-3 break-all text-[13px] text-ink-400">Sub-room {room.subRoomId}, network room <span className="font-mono text-xs">{room.photonRegionId}/{room.photonRoomId}</span></p>
      </div>
    </Modal>
  );
}

function CloseRoom({ room, onClose }: { room: Instance; onClose: () => void }) {
  const toast = useToast();
  // The list keeps updating behind the dialog; the admin decides about the
  // room they opened it on.
  const [target] = useState(room);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const close = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const { kicked } = await post<{ kicked: number[] }>(
        `/rooms/${target.roomId}/instances/${target.roomInstanceId}/close`, { Reason: reason.trim() || null });
      toast.push(kicked.length ? `Closed ${target.roomName}. ${plural(kicked.length, 'player')} sent out.` : `${target.roomName} was already empty.`, 'success');
      announceChange();
      onClose();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal
      title={`Close ${target.roomName}`}
      open
      size="sm"
      onClose={onClose}
      busy={busy}
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="submit" form="close-room" className="btn-danger" disabled={busy}>{busy ? 'Closing…' : 'Close room'}</button>
      </>}
    >
      <form id="close-room" onSubmit={close} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <p className="text-ink-200">
          {plural(room.participants.length, 'player is', 'players are')} sent out: {room.participants.map(nameOf).join(', ')}. They can start a new one straight away. The saved room isn't touched.
        </p>
        <label className="block">
          <span className="label mb-1 block">Message to the players (optional)</span>
          <input value={reason} onChange={e => setReason(e.target.value)} placeholder="Instance closed by admin" className="input" />
        </label>
      </form>
    </Modal>
  );
}
