import { Link, useSearchParams } from 'react-router';
import { nameOf } from '../lib/ops';
import type { PlayerDetail } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { LoadError, Panel } from '../components/Panel';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { PlayerPicker } from '../components/PlayerPicker';
import { RequestLog } from '../components/RequestLog';

// What one player's game has been asking the server for: the first place to
// look when something doesn't work for them.
export function Requests() {
  const [params, setParams] = useSearchParams();
  const id = Number(params.get('player'));
  const valid = Number.isSafeInteger(id) && id > 0;
  const { data, error, refresh } = useLive<PlayerDetail>(valid ? `/players/${id}` : null);
  return (
    <div>
      <PageHeader title="Requests" blurb="See what a player's game asked the server for, and what it answered. Useful when something doesn't work for one person. For everyone together, look at server health." />
      <Panel className="mb-3.5">
        <div className="flex flex-wrap items-center gap-x-5 gap-y-3">
          <div className="w-full sm:w-80"><PlayerPicker label="Player" onPick={p => setParams({ player: String(p.id) })} placeholder={valid ? 'Look at someone else' : 'Name or account number'} /></div>
          {valid && data && data.id === id && (
            <Link to={`/players/${id}`} className="flex items-center gap-2.5 hover:underline">
              <PlayerAvatar id={id} name={data.profileImageName} displayName={nameOf(data)} size={32} />
              <span><b>{nameOf(data)}</b> <span className="text-[13px] text-ink-400">@{data.username}</span></span>
            </Link>
          )}
        </div>
        {error && <LoadError what="this player" error={error} onRetry={refresh} className="mt-3" />}
      </Panel>
      <Panel>
        {valid ? <RequestLog key={id} playerId={id} /> : <Empty title="Choose a player" blurb="Their latest requests show up here." />}
      </Panel>
    </div>
  );
}
