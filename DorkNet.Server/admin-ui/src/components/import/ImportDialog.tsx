import { useState } from 'react';
import { post } from '../../lib/api';
import { plural } from '../../lib/ops';
import { needsConverter, type ArchiveStatus, type NeedKey } from '../../lib/roomArchive';
import { Modal } from '../Modal';
import { PlayerChoice } from '../PlayerChoice';
import type { PickedPlayer } from '../PlayerPicker';

export interface Chosen { id: string; name: string; needs: NeedKey[]; here: boolean }

export function ImportDialog({ rooms, inventions, source, converter, busy: running, onClose, onStarted }: {
  rooms: Chosen[];
  inventions: number;
  source: string | null;
  converter: ArchiveStatus['converter'];
  /** Something else is running on the server. */
  busy: boolean;
  onClose: () => void;
  onStarted: () => void;
}) {
  const [owner, setOwner] = useState<PickedPlayer | null>(null);
  const [replace, setReplace] = useState(false);
  const [olderSaves, setOlderSaves] = useState(false);
  const [withInventions, setWithInventions] = useState(rooms.length === 0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const toConvert = rooms.filter(r => needsConverter(r.needs)).length;
  const here = rooms.filter(r => r.here).length;
  const nothing = rooms.length === 0 && !withInventions;

  const start = async () => {
    setBusy(true);
    setError(null);
    try {
      await post('/room-archive/import', { source, ids: rooms.map(r => r.id), ownerId: owner?.id ?? null, replace, olderSaves, inventions: withInventions });
      onStarted();
    } catch (e) {
      setError((e as Error).message);
      setBusy(false);
    }
  };

  return (
    <Modal
      title={rooms.length === 1 ? `Import ${rooms[0].name}` : rooms.length ? `Import ${plural(rooms.length, 'room')}` : 'Import inventions'}
      open
      onClose={onClose}
      busy={busy}
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="button" className="btn-primary" onClick={start} disabled={busy || running || nothing}>{busy ? 'Starting…' : 'Import'}</button>
      </>}
    >
      <div className="space-y-4">
        {toConvert > 0 && (converter === 'ready'
          ? <p className="text-[13.5px] text-ink-200">{rooms.length === 1 ? 'It is' : `${toConvert} of them are`} converted for this game first, which can take a few minutes for a big room.</p>
          : (
            <p role="alert" className="rounded-lg bg-[rgb(var(--warn-tint))] px-3 py-2 text-[13.5px] text-warn">
              {rooms.length === 1 ? 'It has' : `${toConvert} of them have`} to be converted, but the converter {converter === 'none' ? 'isn\'t set up' : 'isn\'t answering'}. {rooms.length === 1 ? 'It won\'t' : 'Those won\'t'} be imported.
            </p>
          ))}
        <div>
          <PlayerChoice label="Who owns it?" value={owner} onChange={setOwner} disabled={busy} />
          {!owner && <p className="mt-1 text-[13px] text-ink-400">Without a choice, you do.</p>}
        </div>
        <Option checked={replace} onChange={setReplace} disabled={busy} title="Replace rooms that are already here"
          note={`Deletes the room with the same name once the new one is in. ${here ? `${here === 1 ? 'One of these is' : `${here} of these are`} already here and ${here === 1 ? 'is' : 'are'} skipped without this.` : 'Dorms and Rec Room originals are never replaced.'}`} />
        <Option checked={olderSaves} onChange={setOlderSaves} disabled={busy} title="Bring the older saves too"
          note="They show up under Restore in the game. Takes longer and needs more space." />
        {inventions > 0 && <Option checked={withInventions} onChange={setWithInventions} disabled={busy} title={`Import the ${plural(inventions, 'invention')} in this zip`} note="The ones that aren't part of a room." />}
        {running && <p className="text-[13.5px] text-ink-400">Something is running already. You can start this when it is done.</p>}
        {error && <p role="alert" className="text-[13.5px] text-danger">{error}</p>}
      </div>
    </Modal>
  );
}

function Option({ checked, onChange, disabled, title, note }: { checked: boolean; onChange: (v: boolean) => void; disabled: boolean; title: string; note: string }) {
  return (
    <label className="flex cursor-pointer items-start gap-2">
      <input type="checkbox" className="mt-1" checked={checked} disabled={disabled} onChange={e => onChange(e.target.checked)} />
      <span><span className="text-ink-100">{title}</span><span className="block text-[13px] text-ink-400">{note}</span></span>
    </label>
  );
}
