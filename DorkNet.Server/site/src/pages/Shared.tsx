import { useEffect, useState } from 'react';
import { Link, Navigate, useParams, useSearchParams } from 'react-router';
import { get } from '../lib/api';
import type { SiteShared } from '../lib/types';
import { absoluteTime, num } from '../lib/format';
import { Home } from './Home';

type Kind = 'item' | 'invention' | 'event' | 'code';

const LABELS: Record<SiteShared['kind'], string> = {
  item: 'Store item',
  invention: 'Invention',
  event: 'Event',
  friend: 'Friend code',
  meetup: 'Meetup code',
  club: 'Club code',
  room: 'Room code',
  creator: 'Creator code',
  photo: 'Photo code',
  code: 'Code',
};

/** Where to find it in the game; a browser can't open the game by itself. */
function whereInGame(thing: SiteShared): string {
  switch (thing.kind) {
    case 'item': return `Open the Store on your watch and search for “${thing.name}”.`;
    case 'invention': return `Open the Store on your watch, choose Inventions and search for “${thing.name}”.`;
    case 'event': return `Open Events on your watch and search for “${thing.name}”.`;
    default: return 'Open your profile on your watch, choose Use Code and type this in.';
  }
}

export function Shared({ kind }: { kind: Kind }) {
  const { id = '' } = useParams();
  return <SharedCard kind={kind} id={id} />;
}

export function SharedPhoto() {
  const { id } = useParams();
  return <Navigate to={`/photo/${id}`} replace />;
}

/** A share code comes as the address of the home page with `?a=CODE`. */
export function HomeOrCode() {
  const [params] = useSearchParams();
  const code = params.get('a');
  return code ? <SharedCard kind="code" id={code} /> : <Home />;
}

function SharedCard({ kind, id }: { kind: Kind; id: string }) {
  const [thing, setThing] = useState<SiteShared | null>(null);
  const [missing, setMissing] = useState(false);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    let current = true;
    setThing(null);
    setMissing(false);
    get<SiteShared>(`/share/${kind}/${encodeURIComponent(id)}`)
      .then(t => { if (current) setThing(t); })
      .catch(() => { if (current) setMissing(true); });
    return () => { current = false; };
  }, [kind, id]);

  if (missing) return (
    <div className="card !p-8 text-center">
      <h1 className="text-xl font-semibold text-ink-50">
        {kind === 'code' ? 'This code doesn’t work any more' : 'This isn’t available'}
      </h1>
      <p className="text-sm text-ink-400 mt-1">
        {kind === 'code'
          ? 'It has expired or was used up. Ask for a new one.'
          : 'It was removed, or it isn’t shared with everybody.'}
      </p>
      <Link to="/" className="btn-primary text-sm mt-4 inline-flex">Go home</Link>
    </div>
  );

  if (!thing) return <div className="py-10 text-center text-xs text-ink-400">Loading…</div>;

  const copy = () => navigator.clipboard.writeText(thing.name).then(() => setCopied(true), () => setCopied(false));

  return (
    <article className="card overflow-hidden max-w-xl mx-auto">
      {thing.imageUrl && <img src={thing.imageUrl} alt="" className="w-full aspect-video object-cover bg-ink-950" />}
      <div className="p-6 space-y-4">
        <div>
          <p className="text-sm text-ink-400">{LABELS[thing.kind]}</p>
          <div className="flex flex-wrap items-center gap-3">
            <h1 className={`text-2xl font-semibold text-ink-50 break-words ${kind === 'code' ? 'font-mono tracking-wider' : ''}`}>
              {thing.name}
            </h1>
            {kind === 'code' && (
              <button type="button" onClick={copy} className="btn-secondary text-sm">{copied ? 'Copied' : 'Copy'}</button>
            )}
          </div>
          {thing.byPlayerId && thing.byName && (
            <p className="text-sm text-ink-300 mt-1">
              by <Link to={`/players/${thing.byPlayerId}`} className="text-brand-200 hover:underline">{thing.byName}</Link>
            </p>
          )}
        </div>

        {thing.description && <p className="text-sm text-ink-200 whitespace-pre-wrap break-words">{thing.description}</p>}

        <dl className="text-sm text-ink-200 space-y-1">
          {thing.price !== null && <Fact label="Price" value={thing.price === 0 ? 'Free' : `${num(thing.price)} tokens`} />}
          {thing.startsAt && <Fact label="Starts" value={absoluteTime(thing.startsAt)} />}
          {thing.endsAt && <Fact label="Ends" value={absoluteTime(thing.endsAt)} />}
          {thing.roomName && <Fact label="Room" value={`^${thing.roomName}`} />}
        </dl>

        <p className="rounded-lg border border-ink-800 bg-ink-900/60 px-4 py-3 text-sm text-ink-200">{whereInGame(thing)}</p>
        <Link to="/downloads" className="btn-secondary text-sm inline-flex">Get the game</Link>
      </div>
    </article>
  );
}

function Fact({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex gap-2">
      <dt className="text-ink-400 w-16 shrink-0">{label}</dt>
      <dd>{value}</dd>
    </div>
  );
}
