import { Link, useLocation } from 'react-router';
import { CLIENT_BUILD } from '../lib/build';
import { NAV, isActive } from '../lib/nav';
import { useSummary } from '../lib/summary';
import { BrandMark } from './BrandMark';

// "2023.03.21" as "March 2023": which game this server is for.
const [year, month] = CLIENT_BUILD.split('.').map(Number);
const SERVER_NAME = `${new Date(year, month - 1).toLocaleDateString('en', { month: 'long', year: 'numeric' })} server`;

export function Navigation() {
  const { pathname } = useLocation();
  const { data } = useSummary();
  return (
    <nav aria-label="Main" className="flex min-h-full flex-col px-2.5 pb-6 pt-4 text-side-text">
      <div className="flex items-center gap-2.5 px-2.5 pb-3">
        <BrandMark className="size-8" />
        <div>
          <div className="text-lg font-extrabold leading-tight text-white">DorkNet</div>
          <div className="text-[12.5px] text-side-mute" title={`Game version ${CLIENT_BUILD}`}>{SERVER_NAME}</div>
        </div>
      </div>
      {NAV.map(group => (
        <div key={group.title ?? 'top'}>
          {group.title && <div className="mx-2.5 mb-1 mt-4 text-[12.5px] font-medium text-side-mute">{group.title}</div>}
          {group.items.map(item => {
            const count = data && item.count ? item.count(data) : 0;
            const active = isActive(item, pathname);
            return (
              <Link
                key={item.to}
                to={item.to}
                aria-current={active ? 'page' : undefined}
                className={`flex items-center justify-between gap-2 rounded-[5px] px-2.5 py-2 text-sm leading-5 focus-visible:-outline-offset-2 focus-visible:outline-white lg:py-[5px] ${
                  active ? 'bg-side-on font-bold text-white' : 'hover:bg-white/5'
                }`}
              >
                {item.label}
                {count > 0 && (item.alert
                  ? <span className="rounded-full bg-[#c9352b] px-[7px] text-[12.5px] font-bold leading-[19px] text-white">{count}</span>
                  : <span className="text-[13px] font-normal text-side-mute">{count}</span>)}
              </Link>
            );
          })}
        </div>
      ))}
    </nav>
  );
}
