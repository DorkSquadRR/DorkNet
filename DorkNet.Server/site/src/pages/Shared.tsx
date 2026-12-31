import { useEffect, useState } from 'react';
import { Link, Navigate, useParams, useSearchParams } from 'react-router';
import { get } from '../lib/api';
import { sizedPicture, type SiteShared } from '../lib/types';
import { Loading } from '../components/Panel';
import { absoluteTime, plural } from '../lib/format';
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
    <div className="card max-w-lg p-5">
      <h1>
        {kind === 'code' ? 'This code doesn’t work any more' : 'This isn’t available'}
      </h1>
      <p className="mb-4 mt-1 text-ink-400">
        {kind === 'code'
          ? 'It has expired or was used up. Ask for a new one.'
          : 'It was removed, or it isn’t shared with everybody.'}
      </p>
      <Link to="/" className="btn-secondary">Go home</Link>
    </div>
  );

  if (!thing) return <Loading what="the link" />;

  const copy = () => navigator.clipboard.writeText(thing.name).then(() => setCopied(true), () => setCopied(false));

  return (
    <article className="card max-w-xl overflow-hidden">
      {thing.imageUrl && <img src={sizedPicture(thing.imageUrl, 960)} alt="" className="aspect-video w-full bg-ink-850 object-cover" />}
      <div className="space-y-4 p-5">
        <div>
          <p className="text-[13px] text-ink-400">{LABELS[thing.kind]}</p>
          <div className="flex flex-wrap items-center gap-3">
            <h1 className={kind === 'code' ? 'font-mono tracking-wider' : undefined}>
              {thing.name}
            </h1>
            {kind === 'code' && (
              <button type="button" onClick={copy} className="btn-secondary btn-sm">{copied ? 'Copied' : 'Copy'}</button>
            )}
          </div>
          {thing.byPlayerId && thing.byName && (
            <p className="mt-1 text-ink-300">
              by <Link to={`/players/${thing.byPlayerId}`} className="link">{thing.byName}</Link>
            </p>
          )}
        </div>

        {thing.description && <p className="whitespace-pre-wrap">{thing.description}</p>}

        <dl className="space-y-1">
          {thing.price !== null && <Fact label="Price" value={thing.price === 0 ? 'Free' : plural(thing.price, 'token')} />}
          {thing.startsAt && <Fact label="Starts" value={absoluteTime(thing.startsAt)} />}
          {thing.endsAt && <Fact label="Ends" value={absoluteTime(thing.endsAt)} />}
          {thing.roomName && <Fact label="Room" value={`^${thing.roomName}`} />}
        </dl>

        <p className="rounded-lg bg-ink-850 px-4 py-3">{whereInGame(thing)}</p>
        <Link to="/downloads" className="btn-secondary">Get the game</Link>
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
