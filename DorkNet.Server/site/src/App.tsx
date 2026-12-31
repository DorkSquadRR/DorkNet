import { lazy, Suspense } from 'react';
import { Routes, Route, Navigate } from 'react-router';
import { Header } from './components/Header';
import { Feed } from './pages/Feed';
import { PhotoDetail } from './pages/PhotoDetail';
import { Players } from './pages/Players';
import { PlayerProfile } from './pages/PlayerProfile';
import { Rooms } from './pages/Rooms';
import { Join } from './pages/Join';
import { BanAppeal } from './pages/BanAppeal';
import { Downloads } from './pages/Downloads';
import { Link as LinkAccount } from './pages/Link';
import { Account } from './pages/Account';
import { NotFound } from './pages/NotFound';
import { HomeOrCode, Shared, SharedPhoto } from './pages/Shared';

// The Quest installer pulls in the WebUSB/ADB stack; load it only on /quest.
const Quest = lazy(() => import('./pages/Quest').then((m) => ({ default: m.Quest })));

export function App() {
  return (
    <div className="min-h-screen flex flex-col">
      <Header />
      <main className="flex-1 mx-auto w-full max-w-6xl px-4 sm:px-6 py-6">
        <Routes>
          <Route path="/" element={<HomeOrCode />} />
          <Route path="/feed" element={<Feed />} />
          <Route path="/photo/:id" element={<PhotoDetail />} />
          <Route path="/players" element={<Players />} />
          <Route path="/players/:id" element={<PlayerProfile />} />
          <Route path="/rooms" element={<Rooms />} />
          <Route path="/join" element={<Join />} />
          <Route path="/ban-appeal" element={<BanAppeal />} />
          <Route path="/quest" element={<Suspense fallback={null}><Quest /></Suspense>} />
          <Route path="/downloads" element={<Downloads />} />
          <Route path="/link" element={<LinkAccount />} />
          <Route path="/account" element={<Account />} />
          {/* What the game's Share buttons copy. */}
          {['', '/d'].flatMap(base => [
            <Route key={`${base}item`} path={`${base}/store/item/:id`} element={<Shared kind="item" />} />,
            <Route key={`${base}invention`} path={`${base}/store/invention/:id`} element={<Shared kind="invention" />} />,
            <Route key={`${base}event`} path={`${base}/event/:id/:code?`} element={<Shared kind="event" />} />,
            <Route key={`${base}image`} path={`${base}/image/:id`} element={<SharedPhoto />} />,
            <Route key={`${base}feed`} path={`${base}/feed/image/:id`} element={<SharedPhoto />} />,
          ])}
          {/* Legacy paths from the vanilla-JS feed.localhost site */}
          <Route path="/p/:id" element={<RedirectPhoto />} />
          <Route path="/u/:id" element={<RedirectPlayer />} />
          <Route path="*" element={<NotFound />} />
        </Routes>
      </main>
      <footer className="border-t border-ink-800 text-xs text-ink-400">
        <div className="mx-auto max-w-6xl px-4 sm:px-6 py-4 flex flex-wrap items-center justify-between gap-2">
          <span>DorkNet — a private Rec Room server.</span>
          <span>
            <a className="hover:text-ink-200" href="https://github.com/Alexa-RR/Dorknet">GitHub</a>
            <span className="mx-2">·</span>
            <a className="hover:text-ink-200" href="/admin">Admin</a>
          </span>
        </div>
      </footer>
    </div>
  );
}

// Small redirect shims so old #/p/123 / #/u/45 links keep working.
import { useParams } from 'react-router';
function RedirectPhoto()  { const { id } = useParams(); return <Navigate to={`/photo/${id}`}  replace />; }
function RedirectPlayer() { const { id } = useParams(); return <Navigate to={`/players/${id}`} replace />; }
