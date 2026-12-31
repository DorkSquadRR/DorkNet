import { useEffect, useState } from 'react';
import { Link } from 'react-router';
import { fetchBlob } from '../../lib/api';
import { fileSize, shortDate } from '../../lib/format';
import { plural } from '../../lib/ops';
import { NEEDS, placeOf, sourceQuery, type RoomDetails } from '../../lib/roomArchive';
import { useLive } from '../../lib/useLive';
import { Modal } from '../Modal';
import { LoadError, Loading } from '../Panel';
import { Status } from '../Status';
import { NeedBadges } from './NeedBadges';

// The Unity a scenery file was made for.
const UNITY: Record<number, string> = { 1: 'this game', 2: 'a later game', 3: 'a later game', 5: 'the latest game' };

export function RoomDetailsDialog({ id, source, onClose, onOpen, onImport }: {
  id: string;
  source: string | null;
  onClose: () => void;
  onOpen: (id: string) => void;
  onImport: (id: string, details: RoomDetails) => void;
}) {
  const { data, error, stale, refresh } = useLive<RoomDetails>(`/room-archive/rooms/${id}?${sourceQuery(source)}`);
  const room = stale ? null : data?.room;
  return (
    <Modal
      title={room?.name ?? 'Room'}
      open
      onClose={onClose}
      size="xl"
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose}>Close</button>
        <button type="button" className="btn-primary" disabled={!room || !!room.problem} onClick={() => onImport(id, data!)}>Import this room…</button>
      </>}
    >
      {error && <LoadError what="this room" error={error} onRetry={refresh} />}
      {!room && !error && <Loading what="the room" />}
      {room && data && (
        <div className="space-y-5">
          <div className="flex flex-col gap-4 sm:flex-row">
            {room.picture && <ArchivePicture id={id} source={source} />}
            <div className="min-w-0 flex-1 space-y-2">
              <p className="whitespace-pre-line text-[13.5px]">{room.description || <span className="text-ink-400">No description</span>}</p>
              {room.tags.length > 0 && <p className="text-[13px] text-ink-400">{room.tags.map(t => `#${t}`).join(' ')}</p>}
              <p className="text-[13px] text-ink-400">
                Number on rec.net: {room.roomId || 'unknown'}. Made {shortDate(room.createdAt)}, last saved {shortDate(room.lastSavedAt)}. {plural(room.files, 'file')}, {fileSize(room.bytes)}.
              </p>
              <p className="break-all text-[13px] text-ink-400">Folder: {placeOf(room)}</p>
              {data.hereId && <p className="text-[13px]">A room with this name is <Link className="font-semibold hover:underline" to={`/rooms/${data.hereId}`}>already here</Link>.</p>}
            </div>
          </div>

          <section>
            <h3 className="mb-1.5">What it needs</h3>
            {room.problem ? <Status kind="bad">{room.problem}</Status>
              : room.needs.length === 0 ? <Status kind="ok">Nothing. It can be imported as it is.</Status>
              : (
                <ul className="space-y-1.5 text-[13.5px]">
                  {room.needs.map(n => <li key={n}><b>{NEEDS[n].name}.</b> <span className="text-ink-200">{NEEDS[n].explain}</span></li>)}
                </ul>
              )}
            {data.borrowed.length > 0 && <p className="mt-1.5 break-all text-[13px] text-ink-400">Some scenery comes from another copy: {data.borrowed.join(', ')}</p>}
          </section>

          <section>
            <h3 className="mb-1.5">{plural(room.subRooms.length, 'sub-room')}</h3>
            <div className="table-scroll -mx-4 sm:-mx-5">
              <table className="data min-w-[560px]">
                <thead><tr><th>Name</th><th className="num">Saves</th><th>Last saved</th><th className="num">Circuits version</th><th>Studio scenery</th></tr></thead>
                <tbody>
                  {room.subRooms.map(s => (
                    <tr key={s.folder}>
                      <td>{s.name}{s.problem && <span className="block text-[13px] text-danger">{s.problem}</span>}</td>
                      <td className="num">{s.saves}</td>
                      <td className="whitespace-nowrap">{shortDate(s.savedAt)}</td>
                      <td className="num">{s.circuitsVersion || '—'}</td>
                      <td className="text-[13px]">
                        {!s.scenery ? <span className="text-ink-400">None</span>
                          : s.scenery.version === null ? <span className="text-danger">Missing</span>
                          : <>For {UNITY[s.scenery.version] ?? 'a later game'}{s.scenery.fromRoom ? ', from another copy' : s.scenery.save !== s.latestSave ? ', from an older save' : ''}</>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          {data.copies.length > 0 && (
            <section>
              <h3 className="mb-1.5">Other copies</h3>
              <ul className="space-y-2">
                {data.copies.map(c => (
                  <li key={c.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[13px]">
                    <span className="min-w-0 flex-1 break-all">{placeOf(c)}</span>
                    <span className="text-ink-400">{shortDate(c.lastSavedAt)}, {fileSize(c.bytes)}</span>
                    <NeedBadges needs={c.needs} problem={c.problem} />
                    <button type="button" className="btn-secondary btn-sm" onClick={() => onOpen(c.id)}>Show</button>
                  </li>
                ))}
              </ul>
            </section>
          )}
        </div>
      )}
    </Modal>
  );
}

// Asked for with the admin's login, so it can't be a plain <img src>.
function ArchivePicture({ id, source }: { id: string; source: string | null }) {
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let gone = false;
    let made: string | null = null;
    setUrl(null);
    setFailed(false);
    fetchBlob(`/room-archive/rooms/${id}/picture?${sourceQuery(source)}`)
      .then(b => { if (!gone) setUrl(made = URL.createObjectURL(b)); })
      .catch(() => { if (!gone) setFailed(true); });
    return () => { gone = true; if (made) URL.revokeObjectURL(made); };
  }, [id, source]);
  if (failed) return null;
  return (
    <span className="flex aspect-video w-full shrink-0 items-center justify-center overflow-hidden rounded-md bg-ink-850 text-[13px] text-ink-400 sm:w-64">
      {url ? <img src={url} alt="" className="size-full object-cover" onError={() => setFailed(true)} /> : 'Loading…'}
    </span>
  );
}
