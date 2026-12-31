import { useCallback, useEffect, useState } from 'react';
import { get } from '../lib/api';
import type { SitePhoto } from '../lib/types';
import { PhotoCard } from '../components/PhotoCard';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';

const PAGE = 24;

export function Feed() {
  const [items, setItems] = useState<SitePhoto[]>([]);
  const [loading, setLoading] = useState(false);
  const [done, setDone] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  const loadMore = useCallback(async () => {
    if (loading || done) return;
    setLoading(true);
    setErr(null);
    try {
      const next = await get<SitePhoto[]>(`/feed?take=${PAGE}&skip=${items.length}`);
      setItems(prev => [...prev, ...next]);
      if (next.length < PAGE) setDone(true);
    } catch (e) {
      setErr((e as Error).message);
    } finally {
      setLoading(false);
    }
  }, [items.length, loading, done]);

  // Initial load.
  useEffect(() => { void loadMore(); /* eslint-disable-next-line react-hooks/exhaustive-deps */ }, []);

  return (
    <div>
      <PageHeader title="Photos" note="From across the server, newest first" />

      {err && (
        <div role="alert" className="problem mb-3.5">Couldn't load the photos: {err}</div>
      )}

      {items.length === 0 && !loading && !err && (
        <Empty className="card py-10" title="No photos yet" blurb="Pick up the in-game camera, snap a shot, and tap Share." />
      )}

      {items.length > 0 && (
        <div className="photo-grid">
          {items.map(p => <PhotoCard key={p.id} photo={p} />)}
        </div>
      )}

      <div className="py-4 text-center">
        {!done ? (
          <button onClick={loadMore} disabled={loading} className="btn-secondary">
            {loading ? 'Loading…' : 'Load more'}
          </button>
        ) : items.length > 0 && (
          <div className="text-[13px] text-ink-400">You've reached the end.</div>
        )}
      </div>
    </div>
  );
}
