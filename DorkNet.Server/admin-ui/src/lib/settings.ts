// What the settings page reads and writes. The keys mirror the server's
// answers with a lowercase first letter.

export interface ServerSettings {
  signupsDisabled: boolean;
  globalFriendsEnabled: boolean;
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
  itemOfTheWeek: boolean;
}
export interface Weekly { automatic: boolean; challenges: WeeklyChallenge[]; reward: WeeklyReward; updatedAt: string }
export interface RewardOption {
  kind: 'avatar' | 'consumable' | 'equipment';
  label: string;
  giftDropId: number;
  avatarItemDesc: string;
  consumableItemDesc: string;
  equipmentPrefabName: string;
  equipmentModificationGuid: string;
}
export interface ChallengePlace { name: string; scenes: string[] }
export interface RewardOptions { avatarItems: RewardOption[]; consumables: RewardOption[]; equipment: RewardOption[]; places: ChallengePlace[] }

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
// The game checks everything that happens against a small JSON:
//   { ct: 1, ctc: [what to count], t: how many, cc: 0 }
// where what to count is one event that must pass all of `wc`:
//   { ct: 6, vs: [event] }, { ct: 7, vs: [{ l: place }] }, { ct: 9, v: 'won', vs: [true] }
// It knows more than this page offers (WeeklyChallengeCatalog on the server
// says what); such a one is kept as it is until something else is chosen.

export const CHALLENGE_EVENTS = [
  { value: 'played', label: 'Games played to the end', event: 2, won: false },
  { value: 'won', label: 'Games won', event: 2, won: true },
  { value: 'tagged', label: 'Players tagged', event: 4, won: false },
  { value: 'flags', label: 'Flags captured', event: 10, won: false },
] as const;
export type ChallengeEvent = typeof CHALLENGE_EVENTS[number]['value'];
/** Null for what the page can't show: a custom config. `place` null is anywhere. */
export interface ChallengeParts { event: ChallengeEvent | null; place: string | null; amount: number }
export const MAX_CHALLENGE_AMOUNT = 1000;

const clampAmount = (value: number) =>
  Number.isFinite(value) ? Math.min(MAX_CHALLENGE_AMOUNT, Math.max(1, Math.trunc(value))) : 1;

export function buildChallengeConfig(event: ChallengeEvent, place: ChallengePlace | null, amount: number): string {
  const { event: number, won } = CHALLENGE_EVENTS.find(e => e.value === event)!;
  const wc: object[] = [{ ct: 6, vs: [number] }];
  if (won) wc.push({ ct: 9, vs: [true], v: 'won' });
  if (place) wc.push({ ct: 7, vs: place.scenes.map(l => ({ l })) });
  return JSON.stringify({ ct: 1, ctc: [{ ct: 0, wc }], t: clampAmount(amount), cc: 0 });
}

// Only the count changes; what a custom config asks for stays.
export function setChallengeAmount(config: string, amount: number): string {
  try {
    const root = JSON.parse(config) as { ct?: unknown; ctc?: unknown[] } | null;
    if (root && typeof root === 'object')
      return JSON.stringify(root.ct === 1 ? { ...root, t: clampAmount(amount) } : { ct: 1, ctc: [root], t: clampAmount(amount), cc: 0 });
  } catch { /* not a config the game could read either; start over */ }
  return buildChallengeConfig('played', null, amount);
}

export function parseChallengeConfig(config: string, places: ChallengePlace[]): ChallengeParts {
  let amount = 1;
  try {
    const root = JSON.parse(config) as { ct?: unknown; t?: unknown } | null;
    if (root?.ct === 1 && typeof root.t === 'number') amount = clampAmount(root.t);
    // It is one of ours when building it again gives the same.
    const same = JSON.stringify(root);
    for (const { value } of CHALLENGE_EVENTS)
      for (const place of [null, ...places])
        if (buildChallengeConfig(value, place, amount) === same) return { event: value, place: place?.name ?? null, amount };
  } catch { /* shown as custom */ }
  return { event: null, place: null, amount };
}
