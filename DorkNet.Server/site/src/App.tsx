import { lazy, Suspense } from 'react';
import { Routes, Route, Navigate } from 'react-router';
import { Layout } from './components/Layout';
import { Home } from './pages/Home';
import { Feed } from './pages/Feed';
import { PhotoDetail } from './pages/PhotoDetail';
import { Players } from './pages/Players';
import { PlayerProfile } from './pages/PlayerProfile';
import { Rooms } from './pages/Rooms';
import { Join } from './pages/Join';
import { Downloads } from './pages/Downloads';
import { Link as LinkAccount } from './pages/Link';
import { Account } from './pages/Account';
import { NotFound } from './pages/NotFound';

// The Quest installer pulls in the WebUSB/ADB stack; load it only on /quest.
const Quest = lazy(() => import('./pages/Quest').then((m) => ({ default: m.Quest })));

export function App() {
  return (
    <Layout>
      <Routes>
        <Route path="/" element={<Home />} />
        <Route path="/feed" element={<Feed />} />
        <Route path="/photo/:id" element={<PhotoDetail />} />
        <Route path="/players" element={<Players />} />
        <Route path="/players/:id" element={<PlayerProfile />} />
        <Route path="/rooms" element={<Rooms />} />
        <Route path="/join" element={<Join />} />
        <Route path="/quest" element={<Suspense fallback={null}><Quest /></Suspense>} />
        <Route path="/downloads" element={<Downloads />} />
        <Route path="/link" element={<LinkAccount />} />
        <Route path="/account" element={<Account />} />
        {/* Legacy paths from the vanilla-JS feed.localhost site */}
        <Route path="/p/:id" element={<RedirectPhoto />} />
        <Route path="/u/:id" element={<RedirectPlayer />} />
        <Route path="*" element={<NotFound />} />
      </Routes>
    </Layout>
  );
}

// Small redirect shims so old #/p/123 / #/u/45 links keep working.
import { useParams } from 'react-router';
function RedirectPhoto()  { const { id } = useParams(); return <Navigate to={`/photo/${id}`}  replace />; }
function RedirectPlayer() { const { id } = useParams(); return <Navigate to={`/players/${id}`} replace />; }
