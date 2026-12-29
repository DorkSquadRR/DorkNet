// What the settings page reads and writes. The keys mirror the server's
// answers with a lowercase first letter.

export interface ServerSettings {
  signupsDisabled: boolean;
  globalFriendsEnabled: boolean;
  weeklyChallengesCompletedRequired: boolean;
  profanityFilterDisabled: boolean;
  allAvatarItemsOwned: boolean;
  roomBlobVersionClampDisabled: boolean;
  youTubeDisabled: boolean;
  updatedAt: string;
}

export interface SignInSettings {
  configured: boolean;
  displayName: string;
  authority: string;
  clientId: string;
  hasClientSecret: boolean;
  scopes: string[];
  useUserInfoEndpoint: boolean;
  downloadsNeedSignIn: boolean;
  websiteCallback: string;
  adminCallback: string;
  linkedPlayers: number;
  // Why the provider can't be used right now, if it can't.
  problem: string | null;
}

export interface PlayMenuTags { pinnedTags: string[]; popularTags: string[]; trendingTags: string[]; updatedAt: string }
export interface Door { key: string; title: string; query: string }
export interface Doors { doors: Door[]; updatedAt: string }
export interface BaseRooms { names: string[]; available: Array<{ name: string; imageName: string; tagsCsv: string }> }

export interface WeeklyChallenge { index: number; name: string; config: string; description: string; tooltip: string }
export interface WeeklyReward {
  giftDropId: number;
  xp: number;
  tokens: number;
  level: number;
  giftContext: number;
  giftRarity: number;
  avatarItemDesc: string;
  consumableItemDesc: string;
  equipmentPrefabName: string;
  equipmentModificationGuid: string;
}
export interface Weekly { completedRequired: boolean; challenges: WeeklyChallenge[]; reward: WeeklyReward; updatedAt: string }
export interface RewardOption {
  kind: 'avatar' | 'consumable' | 'equipment';
  label: string;
  giftDropId: number;
  avatarItemDesc: string;
  consumableItemDesc: string;
  equipmentPrefabName: string;
  equipmentModificationGuid: string;
}
export interface RewardOptions { avatarItems: RewardOption[]; consumables: RewardOption[]; equipment: RewardOption[] }

export interface GameConfig {
  friendsPostGamePromptUnderFriendCount: number;
  friendsSuggestFriendCodeOnFriendsScreenCount: number;
  screensForceVerification: boolean;
  vrForceVerification: boolean;
  rewardsUseRewardSelection: boolean;
  rewardsSelectionTimeout: number;
  roomDetailsPhotoRollEnabled: boolean;
  loadingNetworkTimeout: number;
  runningNetworkTimeout: number;
  synchronizedFieldRemoveDefaultEntries: boolean;
  renderingDisableSrpBatcher: boolean;
  splitTestSoftOverrides: string;
  splitTestHardOverrides: string;
  splitTestSegmentProbabilities: string;
  updatedAt: string;
}

export interface CircuitsNetworkLimit {
  numPlayersForActivation: number;
  bytes: number;
  bytesTimeWindowFrame60s: number;
  rpcs: number;
  rpcTimeWindowFrame60s: number;
}
export interface CircuitLimits {
  network: CircuitsNetworkLimit[];
  compute: number;
  chips: number;
  cloudValues: number;
  cloudValuesAutosaveSeconds: number;
  unculledChips: number;
  visibleChips: number;
  inkPerChip: number;
  updatedAt: string;
}

export const defaultGameConfig = (): GameConfig => ({
  friendsPostGamePromptUnderFriendCount: 3,
  friendsSuggestFriendCodeOnFriendsScreenCount: 5,
  screensForceVerification: false,
  vrForceVerification: false,
  rewardsUseRewardSelection: false,
  rewardsSelectionTimeout: 30,
  roomDetailsPhotoRollEnabled: false,
  loadingNetworkTimeout: 30,
  runningNetworkTimeout: 30,
  synchronizedFieldRemoveDefaultEntries: false,
  renderingDisableSrpBatcher: false,
  splitTestSoftOverrides: '{}',
  splitTestHardOverrides: '{}',
  splitTestSegmentProbabilities: '{}',
  updatedAt: new Date().toISOString(),
});

export const defaultCircuitLimits = (): CircuitLimits => ({
  network: [{ numPlayersForActivation: 0, bytes: 1_000_000_000, bytesTimeWindowFrame60s: 60, rpcs: 1_000_000_000, rpcTimeWindowFrame60s: 1 }],
  compute: 500_000,
  chips: 30_000,
  cloudValues: 1_000,
  cloudValuesAutosaveSeconds: 300,
  unculledChips: 3_000,
  visibleChips: 3_000,
  inkPerChip: 0,
  updatedAt: new Date().toISOString(),
});

// ── Weekly challenge configs ─────────────────────────────────────────
// The game reads each challenge as a small JSON: { ct: type }, or a count
// (ct 1) wrapped around one when it takes more than one.

export const CHALLENGE_TYPES: Array<{ value: number; label: string; note: string }> = [
  { value: 0, label: 'Any challenge event', note: 'Base Challenge' },
  { value: 2, label: 'Timed buffer', note: 'TimedBufferChallenge' },
  { value: 3, label: 'Dynamic float arithmetic', note: 'DynamicFloatArithmeticChallenge' },
  { value: 4, label: 'Dynamic int arithmetic', note: 'DynamicIntArithmeticChallenge' },
  { value: 6, label: 'Required event type', note: 'RequiredEventTypeChallenge' },
  { value: 7, label: 'Required room scene location', note: 'RequiredRoomSceneLocationChallenge' },
  { value: 8, label: 'Required enemy type', note: 'RequiredEnemyTypeChallenge' },
  { value: 9, label: 'Bool var equals', note: 'BoolVarEqualsChallenge' },
  { value: 11, label: 'Disc golf under par', note: 'DiscGolfFinishUnderParChallenge' },
  { value: 12, label: 'Required game mode activity', note: 'RequiredGameModeActivityChallenge' },
  { value: 13, label: 'Complete game without', note: 'CompleteGameWithoutChallenge' },
  { value: 14, label: 'Required gesture', note: 'RequiredGestureChallenge' },
  { value: 15, label: 'Hitstreak', note: 'HitstreakChallenge' },
  { value: 16, label: 'Hitstreak count', note: 'HitstreakCountChallenge' },
];
const KNOWN_TYPES = new Set(CHALLENGE_TYPES.map(t => t.value));
export const MAX_CHALLENGE_AMOUNT = 1000;

const clampAmount = (value: number) =>
  Number.isFinite(value) ? Math.min(MAX_CHALLENGE_AMOUNT, Math.max(1, Math.trunc(value))) : 1;

export function buildChallengeConfig(type: number, amount: number): string {
  return withAmount({ ct: KNOWN_TYPES.has(type) ? type : 0 }, amount);
}

function withAmount(child: object, amount: number): string {
  const target = clampAmount(amount);
  return JSON.stringify(target <= 1 ? child : { ct: 1, ctc: [child], t: target, cc: 0 });
}

// Only the count changes: which event, room or enemy it asks for stays, and
// so does every one of them when a count holds several.
export function setChallengeAmount(config: string, amount: number): string {
  try {
    const root = JSON.parse(config) as { ct?: unknown; ctc?: unknown[] } | null;
    if (root && typeof root === 'object') {
      if (root.ct !== 1) return withAmount(root, amount);
      if (Array.isArray(root.ctc) && root.ctc.length > 0) return JSON.stringify({ ...root, t: clampAmount(amount) });
    }
  } catch { /* not a config the game could read either; start over */ }
  return buildChallengeConfig(0, amount);
}

export function parseChallengeConfig(config: string): { type: number; amount: number } {
  const known = (type: unknown) => (typeof type === 'number' && KNOWN_TYPES.has(type) ? type : 0);
  try {
    const root = JSON.parse(config) as { ct?: unknown; ctc?: Array<{ ct?: unknown } | null>; t?: unknown } | null;
    if (!root || typeof root !== 'object') return { type: 0, amount: 1 };
    if (root.ct === 1 && Array.isArray(root.ctc) && root.ctc.length > 0)
      return { type: known(root.ctc[0]?.ct), amount: clampAmount(typeof root.t === 'number' ? root.t : 1) };
    return { type: known(root.ct), amount: 1 };
  } catch {
    return { type: 0, amount: 1 };
  }
}
