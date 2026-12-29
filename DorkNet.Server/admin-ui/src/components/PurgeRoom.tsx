import { useState } from 'react';
import { post } from '../lib/api';
import { announceChange } from '../lib/changes';
import { Modal } from './Modal';
import { useToast } from './Toast';

// Deletes a room for good. The server wants the exact name twice, so a slip
// can't wipe someone's room.
export function PurgeRoomDialog({ room, onClose, onDeleted }: { room: { id: number; name: string }; onClose: () => void; onDeleted: () => void }) {
  const toast = useToast();
  const [names, setNames] = useState(['', '']);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const ready = names.every(n => n === room.name);
  const purge = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!ready || busy) return;
    setBusy(true);
    setError(null);
    try {
      await post(`/rooms/${room.id}/purge`, { Reason: 'admin', ConfirmName1: names[0], ConfirmName2: names[1] });
      toast.push(`${room.name} is deleted.`, 'success');
      announceChange();
      onClose();
      onDeleted();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal title={`Delete ${room.name} for good`} open onClose={onClose} busy={busy} size="sm" footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="purge-room" className="btn-danger" disabled={!ready || busy}>{busy ? 'Deleting…' : 'Delete for good'}</button>
    </>}>
      <form id="purge-room" onSubmit={purge} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <p className="text-ink-200">The room, its sub-rooms, every saved version and its picture are gone. This can't be undone. To only hide it, archive it instead.</p>
        {['Type the room name', 'And once more'].map((label, i) => (
          <label key={label} className="block">
            <span className="label mb-1 block">{label}{i === 0 && <>: <b>{room.name}</b></>}</span>
            <input value={names[i]} onChange={e => setNames(n => n.map((old, at) => at === i ? e.target.value : old))} className="input" autoComplete="off" spellCheck={false} data-autofocus={i === 0 || undefined} />
          </label>
        ))}
      </form>
    </Modal>
  );
}
