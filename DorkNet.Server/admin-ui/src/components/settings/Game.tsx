import type { CircuitLimits, CircuitsNetworkLimit, GameConfig } from '../../lib/settings';
import { JsonField, NumberField, SwitchRow } from './Fields';
import type { EditProps } from './PlayMenu';

const pair = 'grid gap-4 sm:grid-cols-2';

export function GameSettings({ value: v, onChange }: EditProps<GameConfig>) {
  const set = (patch: Partial<GameConfig>) => onChange({ ...v, ...patch });
  return (
    <div className="space-y-6">
      <Group title="Friends">
        <div className={pair}>
          <NumberField label="Offer friends after a game below this many friends" code="Friends.PostGamePromptUnderFriendCount" min={0} value={v.friendsPostGamePromptUnderFriendCount} onChange={n => set({ friendsPostGamePromptUnderFriendCount: n })} />
          <NumberField label="Suggest friend codes on the friends screen" code="Friends.SuggestFriendCodeOnFriendsScreenCount" min={0} value={v.friendsSuggestFriendCodeOnFriendsScreenCount} onChange={n => set({ friendsSuggestFriendCodeOnFriendsScreenCount: n })} />
        </div>
      </Group>
      <Group title="Account verification">
        <SwitchRow title="Force it for screen players" code="Screens.ForceVerification" checked={v.screensForceVerification} onChange={on => set({ screensForceVerification: on })} />
        <SwitchRow title="Force it for VR players" code="VR.ForceVerification" checked={v.vrForceVerification} onChange={on => set({ vrForceVerification: on })} />
      </Group>
      <Group title="Rewards">
        <SwitchRow title="Let players choose their reward" code="Rewards.UseRewardSelection" checked={v.rewardsUseRewardSelection} onChange={on => set({ rewardsUseRewardSelection: on })} />
        <div className={pair}><NumberField label="Seconds to choose" code="Rewards.SelectionTimeout" min={0} whole={false} value={v.rewardsSelectionTimeout} onChange={n => set({ rewardsSelectionTimeout: n })} /></div>
      </Group>
      <Group title="Network timeouts">
        <div className={pair}>
          <NumberField label="While loading" code="loadingNetworkTimeout" min={0} whole={false} value={v.loadingNetworkTimeout} onChange={n => set({ loadingNetworkTimeout: n })} />
          <NumberField label="While playing" code="runningNetworkTimeout" min={0} whole={false} value={v.runningNetworkTimeout} onChange={n => set({ runningNetworkTimeout: n })} />
        </div>
      </Group>
      <Group title="Display">
        <SwitchRow title="Photo roll on room pages" code="RoomDetails.PhotoRollEnabled" checked={v.roomDetailsPhotoRollEnabled} onChange={on => set({ roomDetailsPhotoRollEnabled: on })} />
        <SwitchRow title="Turn off the SRP batcher" code="Rendering.DisableSrpBatcher" checked={v.renderingDisableSrpBatcher} onChange={on => set({ renderingDisableSrpBatcher: on })} />
        <SwitchRow title="Leave default values out of synced fields" code="SynchronizedField.RemoveDefaultEntries" checked={v.synchronizedFieldRemoveDefaultEntries} onChange={on => set({ synchronizedFieldRemoveDefaultEntries: on })} />
      </Group>
      <Group title="Split tests">
        <div className="grid gap-4 lg:grid-cols-3">
          <JsonField label="Soft overrides" code="splitTestSoftOverrides" value={v.splitTestSoftOverrides} onChange={s => set({ splitTestSoftOverrides: s })} />
          <JsonField label="Hard overrides" code="splitTestHardOverrides" value={v.splitTestHardOverrides} onChange={s => set({ splitTestHardOverrides: s })} />
          <JsonField label="Segment chances" code="splitTestSegmentProbabilities" value={v.splitTestSegmentProbabilities} onChange={s => set({ splitTestSegmentProbabilities: s })} />
        </div>
      </Group>
    </div>
  );
}

function Group({ title, note, children }: { title: string; note?: string; children: React.ReactNode }) {
  return (
    <div>
      <h3 className="mb-2">{title}</h3>
      {note && <p className="-mt-1 mb-2 text-[13px] text-ink-400">{note}</p>}
      {children}
    </div>
  );
}

export function CircuitSettings({ value: v, onChange }: EditProps<CircuitLimits>) {
  const set = (patch: Partial<CircuitLimits>) => onChange({ ...v, ...patch });
  const setNetwork = (index: number, patch: Partial<CircuitsNetworkLimit>) =>
    set({ network: v.network.map((n, i) => i === index ? { ...n, ...patch } : n) });
  return (
    <div className="space-y-6">
      {v.network.map((n, i) => (
        <Group
          key={i}
          title={v.network.length > 1 ? `Network, from ${n.numPlayersForActivation} players` : 'Network'}
          note="Each amount is spent over a number of frames: 1 is per frame, 60 is about a second. More frames make the limit stricter, so raise the amount instead."
        >
          <div className={pair}>
            <NumberField label="Calls between players" code="Rpcs" min={0} value={n.rpcs} onChange={x => setNetwork(i, { rpcs: x })} />
            <NumberField label="Counted over this many frames" code="RpcTimeWindowFrame60s" min={1} value={n.rpcTimeWindowFrame60s} onChange={x => setNetwork(i, { rpcTimeWindowFrame60s: x })} />
            <NumberField label="Bytes sent" code="Bytes" min={0} value={n.bytes} onChange={x => setNetwork(i, { bytes: x })} />
            <NumberField label="Counted over this many frames" code="BytesTimeWindowFrame60s" min={1} value={n.bytesTimeWindowFrame60s} onChange={x => setNetwork(i, { bytesTimeWindowFrame60s: x })} />
          </div>
        </Group>
      ))}
      <Group title="Room size">
        <div className={pair}>
          <NumberField label="Compute per frame" code="Compute" hint="Keep a limit: it stops a runaway loop. Rec Room used 50,000. At most 10,000,000." min={0} max={10_000_000} value={v.compute} onChange={n => set({ compute: n })} />
          <NumberField label="Chips in a room" code="Chips" hint="Rec Room used 3,000. At most 1,000,000." min={0} max={1_000_000} value={v.chips} onChange={n => set({ chips: n })} />
          <NumberField label="Chips drawn before some are hidden" code="UnculledChips" hint="Rec Room used 500. Higher costs frame rate." min={0} value={v.unculledChips} onChange={n => set({ unculledChips: n })} />
          <NumberField label="Visible chips" code="VisibleChips" hint="Rec Room used 500. Past it, each chip also costs ink." min={0} value={v.visibleChips} onChange={n => set({ visibleChips: n })} />
          <NumberField label="Ink per chip" code="InkPerChip" hint="Out of the room's fixed 30,000. Rec Room used 15; 0 makes chips free." min={0} max={30_000} value={v.inkPerChip} onChange={n => set({ inkPerChip: n })} />
        </div>
      </Group>
      <Group title="Cloud variables">
        <div className={pair}>
          <NumberField label="Cloud variables in a room" code="CloudValues" hint="Rec Room used 100. At most 10,000." min={0} max={10_000} value={v.cloudValues} onChange={n => set({ cloudValues: n })} />
          <NumberField label="Seconds between saves" code="CloudValuesAutosaveSeconds" hint="Rec Room used 300. Lower means more traffic." min={1} value={v.cloudValuesAutosaveSeconds} onChange={n => set({ cloudValuesAutosaveSeconds: n })} />
        </div>
      </Group>
    </div>
  );
}
