import { useState } from 'react';
import { post } from '../lib/api';
import { announceChange } from '../lib/changes';
import { plural } from '../lib/ops';
import { Modal } from './Modal';
import { useToast } from './Toast';

// Closing says "dealt with". It can't be undone, so it asks once and keeps
// a note for the other admins.
export function CloseReportsDialog({ ids, about, onClose }: { ids: number[]; about: string; onClose: () => void }) {
  const toast = useToast();
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const what = ids.length === 1 ? 'the report' : plural(ids.length, 'report');
  const close = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const { closed } = await post<{ closed: number }>('/reports/close', { Ids: ids, Note: note.trim() });
      toast.push(closed === 0 ? 'Another admin had already closed this.' : `Closed ${plural(closed, 'report')} about ${about}.`, 'success');
      announceChange();
      onClose();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };
  return (
    <Modal
      title={`Close ${what} about ${about}`}
      open
      size="sm"
      onClose={onClose}
      busy={busy}
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="submit" form="close-reports" className="btn-primary" disabled={busy}>{busy ? 'Closing…' : `Close ${what}`}</button>
      </>}
    >
      <form id="close-reports" onSubmit={close} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        <p className="text-ink-200">Nothing happens to the player. The report moves to Closed.</p>
        <label className="block">
          <span className="label mb-1 block">Note for other admins (optional)</span>
          <input value={note} onChange={e => setNote(e.target.value)} maxLength={512} placeholder="Watched them for a while, looked fine" className="input" />
        </label>
      </form>
    </Modal>
  );
}
