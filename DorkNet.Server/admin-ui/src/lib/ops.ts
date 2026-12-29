// Answers from AdminOperationsController, plus the plain-language names the
// panel gives to what they contain.

export interface Problem { key: string; title: string; detail: string; since: string | null }

export interface Summary {
  playersOnline: number;
  liveRooms: number;
  openReports: number;
  banned: number;
  problems: Problem[];
}

export type OverviewRange = '1h' | '24h' | '7d' | '30d';
export interface Overview {
  now: string;
  from: string;
  stepMinutes: number;
  compareDays: number;
  online: number;
  peak: number;
  peakAt: string;
  played: number;
  newAccounts: number;
  players: Array<number | null>;
  before: Array<number | null>;
}

export interface HealthCheck {
  key: 'server' | 'database' | 'live' | 'cache' | 'storage';
  state: 'ok' | 'warn' | 'down' | 'off';
  detail: string;
}
export interface Health { checkedAt: string; startedAt: string; checks: HealthCheck[]; problems: Problem[] }

export type HealthRange = '1h' | '8h' | '7d';
export interface RouteUse { route: string; count: number; failed: number; refused: number; median: number | null }
export interface Failure {
  id: number;
  at: string;
  route: string;
  status: number;
  error: string | null;
  playerId: number | null;
  playerName: string | null;
}
export interface HealthRequests {
  from: string;
  now: string;
  stepMinutes: number;
  slowMs: number;
  failed: number[];
  median: Array<number | null>;
  requests: number[];
  routes: RouteUse[];
  failures: Failure[];
}

export type PlayerView = 'online' | 'everyone' | 'new' | 'reported' | 'banned' | 'admins';
export type PlayerSort = 'reports' | 'name' | 'level' | 'tokens' | 'joined' | 'seen';
export interface PlayerRow {
  id: number;
  username: string;
  displayName: string;
  profileImageName: string | null;
  level: number;
  tokens: number;
  reports: number;
  createdAt: string;
  lastSeenAt: string | null;
  bannedUntil: string | null;
  isAdmin: boolean;
  isDeveloper: boolean;
  isCommunityTeam: boolean;
  isJunior: boolean;
  online: boolean;
  roomId: number | null;
  roomName: string | null;
}
export interface PlayersTable {
  total: number;
  counts: Record<PlayerView, number>;
  liveRooms: Array<{ id: number; name: string }>;
  rows: PlayerRow[];
}

export interface PlayerSummary {
  room: {
    roomId: number;
    name: string;
    roomInstanceId: string;
    isPrivate: boolean;
    maxCapacity: number;
    players: number;
    since: string | null;
  } | null;
  openReports: number[];
  bans: number;
  lastBan: { at: string; reason: string; by: string | null } | null;
  kicks: number;
  lastKickAt: string | null;
  notes: Array<{ id: number; text: string; createdAt: string; adminPlayerId: number; by: string | null }>;
}

export type HistoryKind = 'all' | 'moderation' | 'rooms' | 'purchases';
export interface HistoryItem {
  at: string;
  kind: 'report' | 'admin' | 'online' | 'offline' | 'room' | 'purchase' | 'created';
  key: string;
  action: string | null;
  actorId: number | null;
  actorName: string | null;
  refId: number | null;
  text: string | null;
  amount: number | null;
  currencyType: number | null;
  resolved: boolean | null;
  instanceId: string | null;
}

export interface Person { id: number; username: string; name: string; profileImageName: string | null }
export interface QueuedReport {
  id: number;
  message: string;
  createdAt: string;
  targetType: 'player' | 'room' | 'invention' | 'event';
  targetId: number;
  targetName: string | null;
  player: Person | null;
  reporter: Person | null;
  roomId: number | null;
  roomName: string | null;
  online: boolean;
  nowInRoom: string | null;
  resolvedAt: string | null;
  resolutionNote: string | null;
  resolver: Person | null;
}

export interface PlayerBan {
  id: number;
  username: string;
  displayName: string;
  profileImageName: string | null;
  bannedUntil: string;
  lastIp: string | null;
  bannedAt: string | null;
  reason: string | null;
  bannedBy: string | null;
}

export interface ActivityItem {
  id: number;
  at: string;
  adminId: number;
  adminName: string | null;
  action: string;
  targetType: string;
  targetId: string;
  targetName: string | null;
  reason: string | null;
}
export interface ActivityPage {
  more: boolean;
  admins: Array<{ id: number; name: string }>;
  playerNames: Record<string, string>;
  roomNames: Record<string, string>;
  items: ActivityItem[];
}

export interface SearchResults {
  players: Array<{
    id: number; username: string; displayName: string; level: number; reports: number; isAdmin: boolean;
    lastSeenAt: string | null; bannedUntil: string | null; online: boolean; roomName: string | null;
  }>;
  rooms: Array<{
    id: number; name: string; visitCount: number; archived: boolean; ownerName: string | null; playersNow: number;
  }>;
}

export const nameOf = (p: { displayName?: string | null; username: string }) => p.displayName || p.username;

export const isBanned = (until: string | null | undefined) => !!until && new Date(until).getTime() > Date.now();

export const plural = (n: number, one: string, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`;

// ── Requests ─────────────────────────────────────────────────────────

// What a request is for, by its route ("POST /connect/token"). The first
// match wins; anything unlisted falls back to its area below.
const ROUTES: Array<[RegExp, string]> = [
  [/^post \/connect\/token/, 'Sign in'],
  [/^\w+ \/connect\//, 'Check a sign-in'],
  [/photon_access_token|photonregionpings/, 'Connect to voice and movement'],
  [/^\w+ \/(api\/)?versioncheck|^get \/api\/version/, 'Check the game version'],
  [/^\w+ \/eac\//, 'Anti-cheat check'],
  [/heartbeat/, 'Say the player is still online'],
  [/\/(goto|matchmake)\/none/, 'Leave a room'],
  [/\/(goto|matchmake)\/dorm/, 'Go to the dorm'],
  [/\/(goto|matchmake)\//, 'Join a room'],
  [/^get .*\/images\//, 'Load pictures'],
  [/^(post|put) .*(images|promo_images|loadscreen)/, 'Upload a picture'],
  [/^post .*\/upload/, 'Upload a file'],
  [/^(post|put) .*rooms\/\{[^}]+\}\/(subrooms\/\{[^}]+\}\/)?(data|save|saves)/, 'Save a room'],
  [/^post .*rooms\/clone|\/clone$/, 'Copy a room'],
  [/^get .*rooms\/(hot|recommendations|new|base|v\d\/hot)/, 'Browse rooms'],
  [/^get .*rooms\/.*search/, 'Search rooms'],
  [/^get .*rooms?\/(v\d\/)?\{/, 'Load a room'],
  [/^get .*avatar\/v\d\/items|defaultunlocked|defaultbaseavataritems/, 'Load the wardrobe'],
  [/^get .*avatar\/v\d\/gifts/, 'Check for gifts'],
  [/^(post|put) .*(gifts\/|consume)/, 'Open a gift'],
  [/^get .*avatar\//, 'Load an outfit'],
  [/^(post|put) .*avatar\//, 'Save an outfit'],
  [/^post .*(storefronts|econ|purchase|buy)/, 'Buy something'],
  [/^get .*(storefronts|balance)/, 'Load the shop'],
  [/^get .*(config|gameconfigs|gameconfigurations|amplitude)/, 'Load game settings'],
  [/notif.*hub|\/hub\/|\/notify/, 'Connect to live updates'],
  [/^get .*relationships/, 'Load friends'],
  [/relationships/, 'Change friends'],
  [/^get .*(thread|messages)/, 'Load chat'],
  [/thread|messages/, 'Send a message'],
  [/playerreporting/, 'Report a player'],
  [/objectives|challenge|progression/, 'Progress and challenges'],
  [/\(unknown address\)/, 'Unknown address'],
];

const AREAS: Array<[RegExp, string]> = [
  [/\/accounts?\b/, 'accounts'], [/club/, 'clubs'], [/playerevents|\/event/, 'events'], [/rooms?/, 'rooms'],
  [/images/, 'pictures'], [/inventions/, 'inventions'], [/customavataritems/, 'custom shirts'], [/avatar/, 'outfits'],
  [/settings/, 'player settings'], [/players?\b/, 'player details'], [/subscription|subscribe/, 'subscriptions'],
  [/inventory|equipment|consumables/, 'items'], [/leaderboard/, 'leaderboards'], [/playlist/, 'playlists'],
  [/reputation|cheer/, 'cheers'], [/role/, 'roles'], [/communityboard/, 'the community board'],
];

export function requestName(route: string): string {
  const key = route.toLowerCase();
  for (const [pattern, name] of ROUTES) if (pattern.test(key)) return name;
  const area = AREAS.find(([pattern]) => pattern.test(key))?.[1];
  if (!area) return route;
  return key.startsWith('get ') ? `Load ${area}` : key.startsWith('delete ') ? `Remove from ${area}` : `Change ${area}`;
}

// The server names a failing request by its route; say what it is for.
export function problemTitle(p: Problem): string {
  return p.key.startsWith('route:') ? `“${requestName(p.key.slice(6))}” requests are failing` : p.title;
}

export const CHECK_NAMES: Record<HealthCheck['key'], string> = {
  server: 'Game server', database: 'Database', live: 'Live updates', cache: 'Shared cache', storage: 'File storage',
};
export const CHECK_STATES: Record<HealthCheck['state'], { kind: 'ok' | 'warn' | 'bad' | 'off'; word: string }> = {
  ok: { kind: 'ok', word: 'Working' },
  warn: { kind: 'warn', word: 'Having trouble' },
  down: { kind: 'bad', word: 'Not working' },
  off: { kind: 'off', word: 'Not used' },
};
