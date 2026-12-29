import { useChanges } from '../lib/changes';
import { plural } from '../lib/ops';
import type { Instance } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Empty } from '../components/Empty';
import { LiveRoomsTable } from '../components/LiveRooms';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';

export function LiveRooms() {
  const { data, error, refresh } = useLive<Instance[]>('/instances', 10_000);
  useChanges(refresh);
  const players = data?.reduce((n, r) => n + r.participants.length, 0) ?? 0;
  return (
    <div>
      <PageHeader title="Live rooms" note={data && `${plural(data.length, 'room')} with ${plural(players, 'player')}. Updates by itself.`} />
      {error && <LoadError what="the live rooms" error={error} onRetry={refresh} className="mb-3.5" />}
      <div className="card">
        {!data && !error && <Loading what="rooms" />}
        {data?.length === 0 && <Empty title="No live rooms" blurb="A room shows up here as soon as someone is in it." />}
        {data && data.length > 0 && <LiveRoomsTable rooms={data} />}
      </div>
    </div>
  );
}
