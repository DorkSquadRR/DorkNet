import type { Summary } from './ops';

export interface NavItem {
  label: string;
  to: string;
  // Pages that belong to this entry without being its address.
  under?: string[];
  count?: (s: Summary) => number;
  // The count is work waiting, not just a number.
  alert?: boolean;
  // Other words people search for.
  words?: string;
}

export const NAV: Array<{ title: string | null; items: NavItem[] }> = [
  { title: null, items: [
    { label: 'Overview', to: '/', words: 'dashboard home live' },
    { label: 'Reports', to: '/reports', count: s => s.openReports, alert: true, words: 'moderation' },
  ] },
  { title: 'People', items: [
    { label: 'Players', to: '/players', count: s => s.playersOnline, words: 'accounts directory online' },
    { label: 'Bans', to: '/bans', count: s => s.banned, words: 'ip address banned' },
    { label: 'Sign-up codes', to: '/signup-codes', words: 'invite signup' },
  ] },
  { title: 'Rooms', items: [
    { label: 'Live rooms', to: '/live', count: s => s.liveRooms, words: 'instances' },
    { label: 'All rooms', to: '/rooms', words: 'leaderboards dorms originals' },
    { label: 'Import rooms', to: '/import-room', under: ['/import-room-legacy'], words: 'upload zip archive sftp ftp converter' },
  ] },
  { title: 'In the game', items: [
    { label: 'Announcements', to: '/announcements', words: 'broadcast message maintenance' },
    { label: 'Store', to: '/store', words: 'shop items catalog price' },
    { label: 'Plex', to: '/plex', words: 'video player movies shows library streaming account sign in watch history pin' },
    { label: 'Community board', to: '/community', words: 'featured videos pictures' },
    { label: 'Loading tips', to: '/loading-tips', words: 'loading screen' },
    { label: 'Charades words', to: '/charades', words: '3d charades' },
  ] },
  { title: 'Server', items: [
    { label: 'Health', to: '/health', count: s => s.problems.length, alert: true, words: 'errors failures status uptime' },
    { label: 'Requests', to: '/requests', words: 'player logs http' },
    { label: 'Admin activity', to: '/activity', words: 'audit log history' },
    { label: 'Settings', to: '/settings', words: 'options toggles configuration youtube' },
    { label: 'Client tests', to: '/tests', words: 'test cases qa github issues' },
  ] },
];

export function isActive(item: NavItem, path: string): boolean {
  if (item.to === '/') return path === '/';
  return [item.to, ...(item.under ?? [])].some(p => path === p || path.startsWith(`${p}/`));
}

// Settings the search box can jump to: the section on the settings page and
// the words someone might type for it.
export const SETTINGS_INDEX: Array<{ label: string; section: string; words: string }> = [
  { label: 'Allow new accounts', section: 'server', words: 'signups register create account' },
  { label: 'Everyone is friends', section: 'server', words: 'global friends' },
  { label: 'Everyone owns every avatar item', section: 'server', words: 'wardrobe unlock clothes' },
  { label: 'Profanity filter', section: 'server', words: 'swearing censor chat bad language' },
  { label: 'Open rooms saved by newer clients', section: 'server', words: 'version clamp update required' },
  { label: 'Sign-in provider', section: 'sign-in', words: 'oauth oidc openid sso single sign-on identityserver login cloudflare google client id callback redirect' },
  { label: 'Play menu tags', section: 'play-menu', words: 'pinned popular trending filters' },
  { label: 'Rec Center doors', section: 'doors', words: 'reccenter' },
  { label: 'Base rooms', section: 'base-rooms', words: 'create room maker template' },
  { label: 'Weekly challenges', section: 'weekly', words: 'reward xp tokens' },
  { label: 'Friends prompts', section: 'game', words: 'friend code post game' },
  { label: 'Account verification', section: 'game', words: 'force verification email vr screens' },
  { label: 'Reward choice and timer', section: 'game', words: 'selection timeout' },
  { label: 'Network timeouts', section: 'game', words: 'disconnect loading running photon' },
  { label: 'Split tests', section: 'game', words: 'overrides ab experiments' },
  { label: 'Circuit limits', section: 'circuits', words: 'circuitsv2 chips ink rpc bytes compute cloud variables' },
];
