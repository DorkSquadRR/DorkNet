// Answers from RoomArchiveController, and the plain words for them.

export type NeedKey = 'circuits' | 'objects' | 'scenery' | 'sceneryMissing' | 'baseScene' | 'saveDamaged';

export interface ArchiveStatus {
  configured: boolean;
  problem: string | null;
  place: string | null;
  converter: 'none' | 'notAnswering' | 'ready';
  scannedAt: string | null;
  rooms: number;
  problems: string[];
}

export interface Job {
  id: string;
  kind: 'scan' | 'read' | 'import';
  state: 'running' | 'done' | 'failed' | 'stopped';
  startedAt: string;
  finishedAt: string | null;
  now: string | null;
  done: number;
  total: number;
  error: string | null;
  uploadId: string | null;
  items: Array<{
    id: string;
    name: string;
    state: 'waiting' | 'working' | 'done' | 'failed';
    note: string | null;
    roomId: number | null;
    report: string[];
  }>;
}

export type Show = 'all' | 'ready' | 'convert' | 'missing' | 'new' | 'here';

export interface ListedRoom {
  id: string;
  name: string;
  description: string;
  roomId: string;
  path: string;
  inZip: string | null;
  lastSavedAt: string | null;
  bytes: number;
  needs: NeedKey[];
  problem: string | null;
  subRooms: number;
  copies: number;
  hereId: string | null;
}

export interface RoomPage {
  total: number;
  pageSize: number;
  counts: Record<Show, number>;
  inventions: number;
  problems: string[];
  /** Folders, and zips with several rooms. Each comes after the folder it is in. */
  folders: Array<{ path: string; rooms: number }>;
  rooms: ListedRoom[];
}

export interface RoomDetails {
  room: {
    id: string;
    path: string;
    inZip: string | null;
    format: 'studio' | 'export';
    roomId: string;
    name: string;
    description: string;
    tags: string[];
    createdAt: string | null;
    lastSavedAt: string | null;
    picture: string | null;
    files: number;
    bytes: number;
    needs: NeedKey[];
    problem: string | null;
    subRooms: Array<{
      name: string;
      folder: string;
      saves: number;
      savedAt: string | null;
      circuitsVersion: number;
      objectsVersion: number;
      scenery: { version: number | null; save: number | null; fromRoom: string | null } | null;
      latestSave: number | null;
      problem: string | null;
    }>;
  };
  copies: Array<Pick<ListedRoom, 'id' | 'path' | 'inZip' | 'lastSavedAt' | 'bytes' | 'needs' | 'problem'>>;
  borrowed: string[];
  hereId: string | null;
}

export const NEEDS: Record<NeedKey, { name: string; explain: string }> = {
  circuits: { name: 'Newer circuits', explain: 'Its circuits were saved by a later game. The converter takes out what this game doesn\'t know and lists it.' },
  objects: { name: 'Newer objects', explain: 'Places and shapes are saved in a later way. The converter writes them the way this game reads them.' },
  scenery: { name: 'Newer scenery', explain: 'The Studio scenery was made for a later Unity. The converter rebuilds it.' },
  sceneryMissing: { name: 'Scenery missing', explain: 'The archive doesn\'t have the Studio scenery of at least one sub-room. It opens without it.' },
  baseScene: { name: 'Different base room', explain: 'It was built on a base room this game doesn\'t have. It gets the Maker Room instead.' },
  saveDamaged: { name: 'Damaged save', explain: 'The latest save of a sub-room is empty or damaged. That sub-room is left out, and a room that is already here isn\'t replaced.' },
};

const FOR_CONVERTER: readonly NeedKey[] = ['circuits', 'objects', 'scenery'];
export const needsConverter = (needs: NeedKey[]) => needs.some(n => FOR_CONVERTER.includes(n));

export const placeOf = (r: { path: string; inZip: string | null }) => r.inZip ? `${r.path} → ${r.inZip}` : r.path || 'the whole zip';
export const sourceQuery = (source: string | null) => source ? `source=${encodeURIComponent(source)}` : '';
