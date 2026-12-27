import { Navigate, Route, Routes, useLocation } from 'react-router';
import { Layout } from './components/Layout';
import { RequireAuth } from './components/RequireAuth';
import { ToastProvider } from './components/Toast';
import { Activity } from './pages/Activity';
import { Announcements } from './pages/Announcements';
import { Bans } from './pages/Bans';
import { Charades } from './pages/Charades';
import { CommunityBoard } from './pages/CommunityBoard';
import { Health } from './pages/Health';
import { ImportRoom } from './pages/ImportRoom';
import { LegacyImportRoom } from './pages/LegacyImportRoom';
import { LiveRooms } from './pages/LiveRooms';
import { LoadingTips } from './pages/LoadingTips';
import { Login } from './pages/Login';
import { Overview } from './pages/Overview';
import { Player } from './pages/Player';
import { Players } from './pages/Players';
import { Plex } from './pages/Plex';
import { Reports } from './pages/Reports';
import { Requests } from './pages/Requests';
import { Room } from './pages/Room';
import { Rooms } from './pages/Rooms';
import { Settings } from './pages/Settings';
import { SignupCodes } from './pages/SignupCodes';
import { Store } from './pages/Store';
import { TestCases } from './pages/TestCases';

// Addresses from earlier versions of the panel, so bookmarks and links in
// chat still land on the right page.
const MOVED: Record<string, string> = {
  audit: '/activity', logs: '/requests', instances: '/live', broadcast: '/announcements',
  'rr-originals': '/rooms', leaderboards: '/rooms', gift: '/players', passwords: '/players', grants: '/players',
};
const TABS: Record<string, Record<string, string>> = {
  '/players': { bans: '/bans', reports: '/reports' },
  '/activity': { audit: '/activity', logs: '/requests', testcases: '/tests' },
  '/content': { community: '/community', tips: '/loading-tips', charades: '/charades' },
  '/settings': { signup: '/signup-codes', identity: '/settings#sign-in' },
};

function Moved({ children }: { children: React.ReactNode }) {
  const { pathname, search } = useLocation();
  const params = new URLSearchParams(search);
  const player = (pathname === '/players' && params.get('focus')) || (pathname === '/' && params.get('player'));
  if (player && /^\d+$/.test(player)) return <Navigate to={`/players/${player}`} replace />;
  const page = TABS[pathname]?.[params.get('tab') ?? ''];
  return page ? <Navigate to={page} replace /> : children;
}

export default function App() {
  return (
    <ToastProvider>
      <Moved>
        <Routes>
          <Route path="/login" element={<Login />} />
          <Route element={<RequireAuth><Layout /></RequireAuth>}>
            <Route index element={<Overview />} />
            <Route path="reports" element={<Reports />} />
            <Route path="players" element={<Players />} />
            <Route path="players/:id" element={<Player />} />
            <Route path="bans" element={<Bans />} />
            <Route path="signup-codes" element={<SignupCodes />} />
            <Route path="live" element={<LiveRooms />} />
            <Route path="rooms" element={<Rooms />} />
            <Route path="rooms/:id" element={<Room />} />
            <Route path="import-room" element={<ImportRoom />} />
            <Route path="import-room-legacy" element={<LegacyImportRoom />} />
            <Route path="announcements" element={<Announcements />} />
            <Route path="store" element={<Store />} />
            <Route path="plex" element={<Plex />} />
            <Route path="community" element={<CommunityBoard />} />
            <Route path="loading-tips" element={<LoadingTips />} />
            <Route path="charades" element={<Charades />} />
            <Route path="health" element={<Health />} />
            <Route path="requests" element={<Requests />} />
            <Route path="activity" element={<Activity />} />
            <Route path="settings" element={<Settings />} />
            <Route path="tests" element={<TestCases />} />
            <Route path="content" element={<Navigate to="/community" replace />} />
            {Object.entries(MOVED).map(([from, to]) => <Route key={from} path={from} element={<Navigate to={to} replace />} />)}
          </Route>
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </Moved>
    </ToastProvider>
  );
}
