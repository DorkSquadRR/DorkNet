import {
  CHALLENGE_EVENTS, MAX_CHALLENGE_AMOUNT, buildChallengeConfig, parseChallengeConfig, setChallengeAmount,
  type ChallengeEvent, type RewardOption, type RewardOptions, type Weekly, type WeeklyChallenge, type WeeklyReward,
} from '../../lib/settings';
import { Plus, Trash } from '../Icons';
import type { EditProps } from './PlayMenu';
import { Code, NumberField } from './Fields';

export function WeeklySettings({ value, onChange, options }: EditProps<Weekly> & { options: RewardOptions | null }) {
  const places = options?.places ?? [];
  const update = (index: number, patch: Partial<WeeklyChallenge>) =>
    onChange({ ...value, challenges: value.challenges.map((c, i) => i === index ? { ...c, ...patch } : c) });
  const remove = (index: number) =>
    onChange({ ...value, challenges: value.challenges.filter((_, i) => i !== index).map((c, i) => ({ ...c, index: i })) });
  const add = () => onChange({
    ...value,
    challenges: [...value.challenges, { index: value.challenges.length, name: 'New weekly challenge', config: buildChallengeConfig('played', null, 3), description: '', tooltip: '' }],
  });
  return (
    <div className="space-y-5">
      <label className="flex items-start gap-2.5">
        <input type="checkbox" className="mt-0.5" checked={value.automatic} onChange={e => onChange({ ...value, automatic: e.target.checked })} />
        <span>Pick new challenges every week<span className="mt-0.5 block text-xs text-ink-400">{value.automatic ? "These are this week's. Turn it off to write your own." : 'Your own challenges stay the same every week.'}</span></span>
      </label>
      <fieldset disabled={value.automatic} className="space-y-5 disabled:opacity-60">
      <ol className="space-y-5">
        {value.challenges.map((c, i) => {
          const { event, place, amount } = parseChallengeConfig(c.config, places);
          const count = (what: ChallengeEvent, where: string | null) =>
            update(i, { config: buildChallengeConfig(what, places.find(p => p.name === where) ?? null, amount) });
          return (
            <li key={i} className="border-b border-ink-800 pb-5">
              <div className="mb-2 flex items-center justify-between">
                <h3>Challenge {i + 1}</h3>
                <button type="button" className="btn-ghost btn-sm" onClick={() => remove(i)} disabled={value.challenges.length <= 1} aria-label={`Remove challenge ${i + 1}`}><Trash /> Remove</button>
              </div>
              <div className="grid gap-3 sm:grid-cols-2">
                <Text label="Name" value={c.name} onChange={name => update(i, { name })} />
                <Text label="Tooltip" value={c.tooltip} onChange={tooltip => update(i, { tooltip })} />
                <div className="sm:col-span-2"><Text label="Text on the watch (the name when empty)" value={c.description} onChange={description => update(i, { description })} /></div>
                <label className="block">
                  <span className="label mb-1 block">What counts</span>
                  <select className="input" value={event ?? 'custom'} onChange={e => count(e.target.value as ChallengeEvent, place)}>
                    {event === null && <option value="custom">Custom</option>}
                    {CHALLENGE_EVENTS.map(e => <option key={e.value} value={e.value}>{e.label}</option>)}
                  </select>
                </label>
                <label className="block">
                  <span className="label mb-1 block">Where</span>
                  <select className="input" value={event === null ? 'custom' : place ?? ''} onChange={e => count(event ?? 'played', e.target.value || null)}>
                    {event === null && <option value="custom">Custom</option>}
                    <option value="">Any of Rec Room's own games</option>
                    {places.map(p => <option key={p.name} value={p.name}>{p.name}</option>)}
                  </select>
                </label>
                <NumberField label="How many times" min={1} max={MAX_CHALLENGE_AMOUNT} value={amount} onChange={n => update(i, { config: setChallengeAmount(c.config, n) })} />
              </div>
              <Code>{c.config}</Code>
            </li>
          );
        })}
      </ol>
      <button type="button" className="btn-secondary" onClick={add}><Plus /> Add a challenge</button>
      </fieldset>
      <Reward reward={value.reward} options={options} onChange={reward => onChange({ ...value, reward })} />
    </div>
  );
}

function Text({ label, value, onChange }: { label: string; value: string; onChange: (value: string) => void }) {
  return <label className="block"><span className="label mb-1 block">{label}</span><input className="input" value={value} onChange={e => onChange(e.target.value)} /></label>;
}

const NOTHING = { giftDropId: 0, avatarItemDesc: '', consumableItemDesc: '', equipmentPrefabName: '', equipmentModificationGuid: '' };
const sameItem = (a: Omit<RewardOption, 'kind' | 'label' | 'giftDropId'>, b: WeeklyReward) =>
  a.avatarItemDesc === b.avatarItemDesc && a.consumableItemDesc === b.consumableItemDesc
  && a.equipmentPrefabName === b.equipmentPrefabName && a.equipmentModificationGuid === b.equipmentModificationGuid;

function Reward({ reward, options, onChange }: { reward: WeeklyReward; options: RewardOptions | null; onChange: (reward: WeeklyReward) => void }) {
  const groups = [
    { label: 'Avatar items', items: options?.avatarItems ?? [] },
    { label: 'Consumables', items: options?.consumables ?? [] },
    { label: 'Weapon skins', items: options?.equipment ?? [] },
  ];
  const all = groups.flatMap(g => g.items);
  const at = all.findIndex(o => sameItem(o, reward));
  const none = sameItem(NOTHING, reward);
  const choose = (choice: string) => {
    if (choice === 'none' || choice === 'weekly') { onChange({ ...reward, ...NOTHING, itemOfTheWeek: choice === 'weekly' }); return; }
    const o = all[Number(choice)];
    if (o) onChange({
      ...reward, itemOfTheWeek: false, giftDropId: o.giftDropId, avatarItemDesc: o.avatarItemDesc, consumableItemDesc: o.consumableItemDesc,
      equipmentPrefabName: o.equipmentPrefabName, equipmentModificationGuid: o.equipmentModificationGuid,
    });
  };
  const number = (key: 'xp' | 'tokens' | 'giftDropId' | 'level' | 'giftContext' | 'giftRarity', label: string) => (
    <NumberField label={label} min={0} value={reward[key]} onChange={n => onChange({ ...reward, [key]: Math.max(0, n) })} />
  );
  return (
    <div>
      <h3 className="mb-2">Reward</h3>
      <div className="grid gap-3 sm:grid-cols-2">
        {number('xp', 'XP')}
        {number('tokens', 'Tokens')}
        <label className="block sm:col-span-2">
          <span className="label mb-1 block">Item</span>
          <select className="input" value={reward.itemOfTheWeek ? 'weekly' : none ? 'none' : at >= 0 ? String(at) : 'current'} onChange={e => choose(e.target.value)}>
            <option value="weekly">A different store item every week</option>
            <option value="none">No item</option>
            {!none && at < 0 && <option value="current">The item set now</option>}
            {groups.map(g => (
              <optgroup key={g.label} label={g.label}>
                {g.items.map(o => <option key={all.indexOf(o)} value={all.indexOf(o)}>{o.label}</option>)}
              </optgroup>
            ))}
          </select>
          {reward.itemOfTheWeek && <span className="mt-0.5 block text-xs text-ink-400">Players who have the item get the tokens instead.</span>}
          {!none && <Code>{[reward.avatarItemDesc, reward.consumableItemDesc, reward.equipmentPrefabName, reward.equipmentModificationGuid].filter(Boolean).join(' / ')}</Code>}
        </label>
      </div>
      <details className="mt-3">
        <summary className="link w-fit cursor-pointer">More about the gift box</summary>
        <div className="mt-3 grid gap-3 sm:grid-cols-2">
          {number('level', 'Level')}
          {number('giftDropId', 'Gift drop number')}
          {number('giftContext', 'Gift context number')}
          {number('giftRarity', 'Gift rarity number')}
        </div>
      </details>
    </div>
  );
}
