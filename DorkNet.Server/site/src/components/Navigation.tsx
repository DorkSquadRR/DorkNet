import { Link, useLocation } from 'react-router';
import { CLIENT_BUILD, GAME_NAME } from '../lib/build';
import { BrandMark } from './BrandMark';

interface Item { label: string; to: string; under?: string }

const NAV: Item[] = [
  { label: 'Home', to: '/' },
  { label: 'Photos', to: '/feed', under: '/photo/' },
  { label: 'Players', to: '/players', under: '/players/' },
  { label: 'Rooms', to: '/rooms' },
  { label: 'Join', to: '/join' },
  { label: 'Quest', to: '/quest' },
];
// Shown only when the server offers downloads (DorkNet:Downloads:BaseUrl).
const DOWNLOADS: Item = { label: 'Downloads', to: '/downloads' };

export function Brand() {
  return (
    <Link to="/" className="flex shrink-0 items-center gap-2.5 rounded-[5px] focus-visible:outline-white">
      <BrandMark className="size-8" />
      <span>
        <span className="block text-lg font-extrabold leading-tight text-white">DorkNet</span>
        <span className="block whitespace-nowrap text-[12.5px] leading-tight text-side-mute" title={`Game version ${CLIENT_BUILD}`}>{GAME_NAME} server</span>
      </span>
    </Link>
  );
}

// The menu: in a row in the top bar, or stacked in the phone's drawer.
export function Navigation({ hasDownloads, stacked = false }: { hasDownloads: boolean; stacked?: boolean }) {
  const { pathname } = useLocation();
  return (
    <nav aria-label="Main" className={`flex text-side-text ${stacked ? 'flex-col' : 'gap-0.5'}`}>
      {(hasDownloads ? [...NAV, DOWNLOADS] : NAV).map(item => {
        const active = pathname === item.to || (!!item.under && pathname.startsWith(item.under));
        return (
          <Link
            key={item.to}
            to={item.to}
            aria-current={active ? 'page' : undefined}
            className={`rounded-[5px] px-2.5 text-sm leading-5 focus-visible:-outline-offset-2 focus-visible:outline-white ${stacked ? 'py-2' : 'py-1.5'} ${
              active ? 'bg-side-on font-bold text-white' : 'hover:bg-white/5'
            }`}
          >
            {item.label}
          </Link>
        );
      })}
    </nav>
  );
}
