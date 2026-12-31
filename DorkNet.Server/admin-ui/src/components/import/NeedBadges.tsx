import { NEEDS, needsConverter, type NeedKey } from '../../lib/roomArchive';
import { Status } from '../Status';

// Whether a room can come over as it is, and what it will lack.
export function NeedBadges({ needs, problem }: { needs: NeedKey[]; problem: string | null }) {
  if (problem) return <Status kind="bad">Can't be read</Status>;
  const lacks = needs.filter(n => n === 'sceneryMissing' || n === 'baseScene' || n === 'saveDamaged');
  return (
    <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
      {needsConverter(needs) ? <Status kind="warn">Needs converting</Status> : <Status kind="ok">Ready</Status>}
      {lacks.map(n => <span key={n} className="badge-junior" title={NEEDS[n].explain}>{NEEDS[n].name}</span>)}
    </span>
  );
}
