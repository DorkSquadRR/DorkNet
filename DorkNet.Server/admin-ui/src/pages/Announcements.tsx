import { useState } from 'react';
import { activityNote } from '../lib/activity';
import { useChanges } from '../lib/changes';
import { absoluteTime, relativeTime } from '../lib/format';
import type { ActivityPage } from '../lib/ops';
import { useLive } from '../lib/useLive';
import { AnnounceDialog, type AnnounceMode } from '../components/Announce';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';

export function Announcements() {
  const [mode, setMode] = useState<AnnounceMode | null>(null);
  const { data, error, refresh } = useLive<ActivityPage>('/activity?action=broadcast&take=30', 30_000);
  useChanges(refresh);
  return (
    <div>
      <PageHeader title="Announcements" blurb="Reach everyone who is in the game right now. Players who are offline don't get it later." />
      <div className="mb-3.5 grid gap-3.5 lg:grid-cols-2">
        <Panel title="Send a message">
          <p className="mb-3 text-ink-400">Lands in everyone's in-game messages, from the server.</p>
          <button type="button" className="btn-primary" onClick={() => setMode('message')}>Write a message…</button>
        </Panel>
        <Panel title="Maintenance">
          <p className="mb-3 text-ink-400">Shows the game's own countdown, so people can save before you restart. It doesn't restart anything itself.</p>
          <div className="flex flex-wrap gap-2">
            <button type="button" className="btn-secondary" onClick={() => setMode('maintenance')}>Start maintenance…</button>
            <button type="button" className="btn-secondary" onClick={() => setMode('cancel')}>Cancel the countdown…</button>
          </div>
        </Panel>
      </div>
      <Panel title="Sent before">
        {error && <LoadError what="earlier announcements" error={error} onRetry={refresh} />}
        {!data && !error && <Loading what="announcements" />}
        {data?.items.length === 0 && <Empty title="Nothing sent yet" />}
        <ul className="divide-y divide-ink-800">
          {data?.items.map(i => {
            const minutes = /^\[maintenance in (-?\d+) min\]/.exec(i.reason ?? '')?.[1];
            const note = activityNote(i);
            return (
              <li key={i.id} className="py-2.5 first:pt-1">
                <div className="whitespace-pre-line break-words"><b>{minutes === undefined ? '' : Number(minutes) > 0 ? `Maintenance in ${minutes} min. ` : 'Maintenance countdown cancelled. '}</b>{note}</div>
                <div className="text-[13px] text-ink-400">{i.adminName ?? `#${i.adminId}`}, <span title={absoluteTime(i.at)}>{relativeTime(i.at)}</span></div>
              </li>
            );
          })}
        </ul>
      </Panel>
      {mode && <AnnounceDialog mode={mode} onClose={() => setMode(null)} />}
    </div>
  );
}
