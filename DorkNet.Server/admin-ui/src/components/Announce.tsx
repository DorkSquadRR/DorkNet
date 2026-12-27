import { useState } from 'react';
import { post } from '../lib/api';
import { announceChange } from '../lib/changes';
import { plural } from '../lib/ops';
import { useSummary } from '../lib/summary';
import { Modal } from './Modal';
import { useToast } from './Toast';

export type AnnounceMode = 'message' | 'maintenance' | 'cancel';

const TITLES: Record<AnnounceMode, string> = {
  message: 'Announce to everyone online',
  maintenance: 'Start maintenance',
  cancel: 'Cancel the maintenance countdown',
};

// A message to everyone in the game, with or without the game's own
// maintenance countdown.
export function AnnounceDialog({ mode, onClose, onSent }: { mode: AnnounceMode; onClose: () => void; onSent?: () => void }) {
  const toast = useToast();
  const { data } = useSummary();
  const [message, setMessage] = useState(mode === 'maintenance' ? 'The server restarts soon. Save your room and sign out.' : '');
  const [minutes, setMinutes] = useState('10');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const count = Number(minutes);
  const validTime = mode !== 'maintenance' || (Number.isInteger(count) && count >= 1 && count <= 1440);
  const ready = !busy && validTime && (mode !== 'message' || message.trim() !== '');

  const send = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!ready) return;
    setBusy(true);
    setError(null);
    try {
      const res = await post<{ recipients: number }>('/broadcast', {
        Message: message.trim() || null,
        StartsInMinutes: mode === 'message' ? null : mode === 'cancel' ? 0 : count,
      });
      toast.push(`${mode === 'cancel' ? 'Countdown cancelled for' : 'Sent to'} ${plural(res.recipients, 'player')}.`, 'success');
      announceChange();
      onSent?.();
      onClose();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      title={TITLES[mode]}
      open
      onClose={onClose}
      busy={busy}
      footer={<>
        <span className="mr-auto text-[13px] text-ink-400">{data ? `${plural(data.playersOnline, 'player')} online now` : ''}</span>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="submit" form="announce" className="btn-primary" disabled={!ready}>
          {busy ? 'Sending…' : mode === 'maintenance' ? 'Start the countdown' : mode === 'cancel' ? 'Cancel the countdown' : 'Send'}
        </button>
      </>}
    >
      <form id="announce" onSubmit={send} className="space-y-4">
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
        {mode === 'maintenance' && (
          <label className="block">
            <span className="label mb-1 block">Minutes until it starts</span>
            <input inputMode="numeric" value={minutes} onChange={e => setMinutes(e.target.value)} className="input w-28" />
            <span className="mt-1.5 block text-[13px] text-ink-400">{validTime ? "Players see the game's own countdown. The server doesn't stop by itself." : 'Enter 1 to 1,440 minutes.'}</span>
          </label>
        )}
        <label className="block">
          <span className="label mb-1 block">{mode === 'message' ? 'Message' : 'Message (optional)'}</span>
          <textarea value={message} onChange={e => setMessage(e.target.value)} rows={4} className="input" data-autofocus />
          <span className="mt-1.5 block text-[13px] text-ink-400">Lands in everyone's in-game messages.</span>
        </label>
      </form>
    </Modal>
  );
}
