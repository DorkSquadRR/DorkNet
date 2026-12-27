import { Fragment, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { activityNote, activitySentence } from '../lib/activity';
import { get } from '../lib/api';
import { useChanges } from '../lib/changes';
import { absoluteTime, clock, dayHeading } from '../lib/format';
import type { ActivityPage } from '../lib/ops';
import { useLive } from '../lib/useLive';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { useToast } from '../components/Toast';

const ABOUT = [['', 'Everything'], ['player', 'Players'], ['room', 'Rooms'], ['report', 'Reports'], ['server', 'The server and content']] as const;

export function Activity() {
  const [params, setParams] = useSearchParams();
  const admin = params.get('admin') ?? '';
  const about = params.get('about') ?? '';
  const set = (key: string, value: string) => setParams(p => {
    const next = new URLSearchParams(p);
    if (value) next.set(key, value); else next.delete(key);
    return next;
  }, { replace: true });
  const query = new URLSearchParams({ take: '60' });
  if (admin) query.set('adminId', admin);
  if (about) query.set('target', about);
  return <Entries key={String(query)} base={`/activity?${query}`} filters={{ admin, about, set }} />;
}

interface Filters { admin: string; about: string; set: (key: string, value: string) => void }

function Entries({ base, filters }: { base: string; filters: Filters }) {
  const toast = useToast();
  const [older, setOlder] = useState<ActivityPage | null>(null);
  const [busy, setBusy] = useState(false);
  // Holds still while older entries are open, so none slip in between.
  const { data, error, refresh } = useLive<ActivityPage>(base, older ? 0 : 15_000);
  useChanges(() => { setOlder(null); void refresh(); });
  const items = [...(data?.items ?? []), ...(older?.items ?? [])];
  const names = { players: { ...data?.playerNames, ...older?.playerNames }, rooms: { ...data?.roomNames, ...older?.roomNames } };
  const more = older ? older.more : data?.more;
  const loadMore = async () => {
    setBusy(true);
    try {
      const page = await get<ActivityPage>(`${base}&before=${items[items.length - 1].id}`);
      setOlder(o => ({
        ...page, items: [...(o?.items ?? []), ...page.items],
        playerNames: { ...o?.playerNames, ...page.playerNames }, roomNames: { ...o?.roomNames, ...page.roomNames },
      }));
    } catch (e) {
      toast.push(`Couldn't load older activity: ${(e as Error).message}`, 'error');
    } finally {
      setBusy(false);
    }
  };
  const admins = data?.admins ?? [];
  return (
    <div>
      <PageHeader title="Admin activity" note="Everything admins do here is kept." actions={<>
        <label className="flex items-center gap-2 text-[13px] text-ink-400">By
          <select className="input !w-auto" value={filters.admin} onChange={e => filters.set('admin', e.target.value)}>
            <option value="">any admin</option>
            {filters.admin && !admins.some(a => String(a.id) === filters.admin) && <option value={filters.admin}>#{filters.admin}</option>}
            {admins.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        </label>
        <label className="flex items-center gap-2 text-[13px] text-ink-400">About
          <select className="input !w-auto" value={filters.about} onChange={e => filters.set('about', e.target.value)}>
            {ABOUT.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>
      </>} />
      {error && <LoadError what="the activity" error={error} onRetry={refresh} className="mb-3.5" />}
      <Panel>
        {!data && !error && <Loading what="activity" />}
        {data && items.length === 0 && <Empty title="Nothing found" blurb={filters.admin || filters.about ? 'Nothing matches these filters.' : 'What admins do shows up here.'} />}
        <ul>
          {items.map((i, n) => {
            const day = dayHeading(i.at);
            const note = activityNote(i);
            return (
              <Fragment key={i.id}>
                {(n === 0 || dayHeading(items[n - 1].at) !== day) && <li className={`pb-1.5 text-[13px] font-semibold text-ink-400 ${n ? 'pt-4' : ''}`}>{day}</li>}
                <li className="grid grid-cols-[76px_1fr] border-t border-ink-800 py-2">
                  <span className="text-[13px] leading-[1.6] text-ink-400" title={absoluteTime(i.at)}>{clock(new Date(i.at))}</span>
                  <div className="min-w-0">
                    <Link to={`/players/${i.adminId}`} className="font-bold hover:underline">{i.adminName ?? `#${i.adminId}`}</Link> {activitySentence(i, names)}
                    {note && <div className="break-words text-[13px] text-ink-400">“{note}”</div>}
                  </div>
                </li>
              </Fragment>
            );
          })}
        </ul>
        {more && <button type="button" className="btn-secondary mt-2" onClick={loadMore} disabled={busy}>{busy ? 'Loading…' : 'Show older'}</button>}
      </Panel>
    </div>
  );
}
