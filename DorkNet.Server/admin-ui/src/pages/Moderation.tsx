import { Players } from './Players';
import { Bans } from './Bans';
import { Reports } from './Reports';
import { PageHeader } from '../components/PageHeader';
import { useTabParam } from '../components/Tabs';

// Unified moderation hub. The account directory (with its per-player
// detail / ban / grant / gift / password modal), the active-ban list,
// and the open-report queue were three separate menu entries — they
// describe one workflow, so they're tabs of one page now. The old
// /bans and /reports routes redirect here with ?tab= preselected.
export function Moderation() {
  const [tab] = useTabParam<'directory' | 'bans' | 'reports'>('directory', ['directory', 'bans', 'reports']);
  return (
    <div>
      <PageHeader title={({ directory: 'Players', bans: 'Bans', reports: 'Reports' })[tab]} />
      {tab === 'directory' && <Players embedded />}
      {tab === 'bans' && <Bans embedded />}
      {tab === 'reports' && <Reports embedded />}
    </div>
  );
}
