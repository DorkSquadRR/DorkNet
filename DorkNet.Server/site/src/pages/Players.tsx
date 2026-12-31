import { useEffect, useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { get } from '../lib/api';
import type { SitePlayerCard } from '../lib/types';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading } from '../components/Panel';

export function Players() {
  const [params, setParams] = useSearchParams();
  const initialQ = params.get('q') ?? '';
  const [q, setQ] = useState(initialQ);
  const [rows, setRows] = useState<SitePlayerCard[] | null>(null);
  const [loading, setLoading] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  // Debounced search — fires 250 ms after the last keystroke. Reuses
  // the URL ?q= param so search results are linkable / shareable and
  // the back button restores the last query.
  const debounce = useMemo(() => {
    let t: number | undefined;
    return (value: string) => {
      window.clearTimeout(t);
      t = window.setTimeout(() => {
        setParams(value ? { q: value } : {}, { replace: true });
        if (!value.trim()) { setRows([]); return; }
        setLoading(true);
        setErr(null);
        get<SitePlayerCard[]>(`/players/search?q=${encodeURIComponent(value.trim())}&take=40`)
          .then(setRows)
          .catch(e => setErr((e as Error).message))
          .finally(() => setLoading(false));
      }, 250);
    };
  }, [setParams]);

  useEffect(() => {
    const next = params.get('q') ?? '';
    setQ(current => current === next ? current : next);
  }, [params]);

  useEffect(() => { debounce(q); }, [q, debounce]);

  return (
    <div>
      <PageHeader title="Players" />

      <input
        type="search"
        autoFocus
        value={q}
        onChange={e => setQ(e.target.value)}
        aria-label="Display name or username"
        placeholder="Display name or username"
        className="input mb-3.5 max-w-[460px]"
      />

      {err && (
        <div role="alert" className="problem mb-3.5">Couldn't search: {err}</div>
      )}

      {loading && !rows?.length && <Loading what="players" />}

      {!loading && rows && rows.length === 0 && q.trim().length > 0 && (
        <Empty className="card py-10" title="No matches" blurb="Try a different name." />
      )}

      {!loading && !err && (!q.trim() || rows === null) && (
        <Empty className="card py-10" title="Look someone up" blurb="Type a username or display name above." />
      )}

      {rows && rows.length > 0 && (
        <ul className="card divide-y divide-ink-800 overflow-hidden">
          {rows.map(p => (
            <li key={p.id}>
              <Link
                to={`/players/${p.id}`}
                className="flex items-center gap-3 px-4 py-2.5 transition-colors hover:bg-ink-900 focus-visible:-outline-offset-2 sm:px-[18px]"
              >
                <PlayerAvatar id={p.id} image={p.profileImageUrl} displayName={p.displayName || p.username} />
                <div className="min-w-0 flex-1">
                  <div className="flex items-center gap-2 font-bold">
                    <span className="truncate">{p.displayName || p.username}</span>
                    {p.isAdmin && <span className="badge-admin">Admin</span>}
                    {p.isVerified && !p.isAdmin && <span className="badge-neutral">Verified</span>}
                    {p.isJunior && <span className="badge-junior">Junior</span>}
                  </div>
                  <div className="truncate text-[12.5px] text-ink-400">@{p.username}, #{p.id}</div>
                </div>
                <span className="shrink-0 text-[13px] text-ink-400">Level {p.level}</span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
