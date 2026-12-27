import { useEffect, useState } from 'react';
import { api, del, get, post } from '../lib/api';
import { getMe } from '../lib/auth';
import { announceChange } from '../lib/changes';
import { GIVEABLE_CURRENCIES, TOKENS, currencyName, num, relativeTime } from '../lib/format';
import { nameOf, plural } from '../lib/ops';
import type { PlayerDetail } from '../lib/types';
import { Confirm } from './Confirm';
import { Modal } from './Modal';
import { Panel } from './Panel';
import { usePlayerActions } from './PlayerActions';
import { usePlayerToast } from './Toast';

type Tool = 'name' | 'role' | 'balance' | 'items' | 'gifts' | 'avatar' | 'delete';
interface ToolProps { player: PlayerDetail; onClose: () => void }

// The rarer things an admin does to an account, each in its own dialog.
export function AccountTools({ player, onDeleted }: { player: PlayerDetail; onDeleted: () => void }) {
  const act = usePlayerActions();
  const [tool, setTool] = useState<Tool | null>(null);
  const props = { player, onClose: () => setTool(null) };
  const button = (key: Tool, label: string, className = 'btn-secondary') => (
    <button type="button" className={`${className} btn-sm`} onClick={() => setTool(key)}>{label}</button>
  );
  return (
    <Panel title="Account tools">
      <div className="flex flex-wrap gap-2">
        <button type="button" className="btn-secondary btn-sm" onClick={() => act('password', [{ id: player.id, username: player.username, name: nameOf(player) }])}>Reset password…</button>
        {button('role', 'Role and access…')}
        {button('name', 'Change name…')}
        {button('balance', 'Tokens, XP and level…')}
        {button('items', 'Unlock items…')}
        {button('gifts', 'Unopened gifts…')}
        {button('avatar', 'Reset avatar…')}
        {button('delete', 'Delete account…', 'btn-warn')}
      </div>
      {tool === 'name' && <NameDialog {...props} />}
      {tool === 'role' && <RoleDialog {...props} />}
      {tool === 'balance' && <BalanceDialog {...props} />}
      {tool === 'items' && <ItemsDialog {...props} />}
      {tool === 'gifts' && <GiftsDialog {...props} />}
      {tool === 'avatar' && <AvatarDialog {...props} />}
      {tool === 'delete' && <DeleteDialog {...props} onDeleted={onDeleted} />}
    </Panel>
  );
}

// Runs one request at a time and shows what went wrong where it happened.
function useRun(player: PlayerDetail) {
  const toast = usePlayerToast(player.username);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const run = async (fn: () => Promise<unknown>, done: string): Promise<boolean> => {
    setBusy(true);
    setError(null);
    try {
      await fn();
      toast.push(done, 'success');
      return true;
    } catch (e) {
      setError((e as Error).message);
      return false;
    } finally {
      setBusy(false);
      // Even after an error: a request that timed out may have worked.
      announceChange();
    }
  };
  return { busy, error, run, alert: error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p> };
}

function NameDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  const [display, setDisplay] = useState(player.displayName);
  const [username, setUsername] = useState(player.username);
  // Compared with what was there when the dialog opened: one of the two may
  // already be saved when the other fails.
  const [saved, setSaved] = useState({ display: player.displayName, username: player.username });
  const newDisplay = display.trim() !== saved.display && display.trim() !== '';
  const newUsername = username.trim() !== saved.username;
  const valid = /^[A-Za-z0-9_-]{2,24}$/.test(username.trim());
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (newDisplay) {
      if (!await run(() => post(`/players/${player.id}/displayName`, { DisplayName: display.trim() }), `Display name is now ${display.trim()}.`)) return;
      setSaved(s => ({ ...s, display: display.trim() }));
    }
    if (newUsername) {
      if (!await run(() => post(`/players/${player.id}/username`, { Username: username.trim() }), `Username is now @${username.trim()}.`)) return;
    }
    onClose();
  };
  return (
    <Modal title={`Change the name of ${nameOf(player)}`} open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="change-name" className="btn-primary" disabled={busy || !valid || !(newDisplay || newUsername)}>{busy ? 'Saving…' : 'Save'}</button>
    </>}>
      <form id="change-name" onSubmit={save} className="space-y-4">
        {alert}
        <label className="block">
          <span className="label mb-1 block">Display name</span>
          <input value={display} onChange={e => setDisplay(e.target.value)} className="input" />
          <span className="mt-1.5 block text-[13px] text-ink-400">What others see above their head.</span>
        </label>
        <label className="block">
          <span className="label mb-1 block">Username</span>
          <input value={username} onChange={e => setUsername(e.target.value)} className="input" />
          <span className="mt-1.5 block text-[13px] text-ink-400">What they sign in with. 2 to 24 letters, numbers, _ or -.</span>
        </label>
      </form>
    </Modal>
  );
}

const BADGES = [
  ['isVerified', 'Verified', 'A blue check on their profile.'],
  ['isDeveloper', 'Developer', 'Can wear the Developer badge in the game.'],
  ['isCommunityTeam', 'Community team', 'Can wear the Community Team badge in the game.'],
  ['isJunior', 'Junior', "The game's limits for children apply."],
] as const;

const PLEX = ['canUsePlex', 'Plex on video players', 'Can browse the server\'s Plex library on the watch, play it in rooms they own, and suggest titles in other rooms. Also gives them Continue watching and History. Anyone can watch what is already on. Admins can always do all of this.'] as const;

function RoleDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  const self = getMe()?.id === player.id;
  const [admin, setAdmin] = useState(player.isAdmin);
  const [savedAdmin, setSavedAdmin] = useState(player.isAdmin);
  const start = { isVerified: player.isVerified, isDeveloper: player.isDeveloper, isCommunityTeam: player.isCommunityTeam, isJunior: player.isJunior, canUsePlex: player.canUsePlex };
  const [badges, setBadges] = useState(start);
  const [first] = useState(start);
  const badgesChanged = [...BADGES, PLEX].some(([k]) => badges[k] !== first[k]);
  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (admin !== savedAdmin) {
      if (!await run(() => post(`/players/${player.id}/${admin ? 'promote' : 'demote'}`), admin ? 'Is an admin now.' : 'Is no longer an admin.')) return;
      setSavedAdmin(admin);
    }
    if (badgesChanged) {
      if (!await run(() => post(`/players/${player.id}/flags`, {
        IsVerified: badges.isVerified, IsDeveloper: badges.isDeveloper, IsCommunityTeam: badges.isCommunityTeam, IsJunior: badges.isJunior, CanUsePlex: badges.canUsePlex,
      }), 'Role and access saved.')) return;
    }
    onClose();
  };
  return (
    <Modal title={`Role and access of ${nameOf(player)}`} open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="change-role" className="btn-primary" disabled={busy || !(admin !== savedAdmin || badgesChanged)}>{busy ? 'Saving…' : 'Save'}</button>
    </>}>
      <form id="change-role" onSubmit={save} className="space-y-4">
        {alert}
        <label className="flex items-start gap-2.5">
          <input type="checkbox" className="mt-0.5" checked={admin} disabled={self} onChange={e => setAdmin(e.target.checked)} data-autofocus={self ? undefined : true} />
          <span><b>Admin</b><span className="block text-[13px] text-ink-400">{self ? "You can't remove yourself. Ask another admin." : 'Can use this panel and do everything in it, and can’t be banned.'}</span></span>
        </label>
        <div className="space-y-3 border-t border-ink-800 pt-4">
          {[...BADGES, PLEX].map(([key, label, hint]) => (
            <label key={key} className="flex items-start gap-2.5">
              <input type="checkbox" className="mt-0.5" checked={badges[key]} onChange={e => setBadges(b => ({ ...b, [key]: e.target.checked }))} />
              <span><b>{label}</b><span className="block text-[13px] text-ink-400">{hint}</span></span>
            </label>
          ))}
        </div>
      </form>
    </Modal>
  );
}

function BalanceDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  const [currency, setCurrency] = useState(TOKENS);
  const [amount, setAmount] = useState('');
  const [xp, setXp] = useState('');
  const [level, setLevel] = useState(String(player.level));
  const whole = (s: string) => (s.trim() !== '' && Number.isInteger(Number(s)) ? Number(s) : null);
  const balance = player.balances.find(b => b.currencyType === currency)?.balance ?? 0;
  const change = whole(amount);
  const newXp = whole(xp);
  const newLevel = whole(level);
  const row = 'grid grid-cols-[1fr_auto] items-end gap-2';
  return (
    <Modal title={`Tokens, XP and level of ${nameOf(player)}`} open onClose={onClose} footer={<button type="button" className="btn-secondary" onClick={onClose}>Done</button>}>
      <div className="space-y-5">
        {alert}
        <form onSubmit={async e => { e.preventDefault(); if (change && await run(() => post(`/players/${player.id}/currency`, { CurrencyType: currency, Amount: change, Reason: 'admin_grant' }), `${change > 0 ? 'Added' : 'Took away'} ${num(Math.abs(change))} ${currencyName(currency)}.`)) setAmount(''); }}>
          <div className="grid items-end gap-2 sm:grid-cols-[1fr_1fr_auto]">
            <label className="block"><span className="label mb-1 block">Currency</span>
              <select value={currency} onChange={e => setCurrency(Number(e.target.value))} className="input">{GIVEABLE_CURRENCIES.map(c => <option key={c.value} value={c.value}>{c.label}</option>)}</select></label>
            <label className="block"><span className="label mb-1 block">Add, or take with a minus</span>
              <input inputMode="numeric" value={amount} onChange={e => setAmount(e.target.value)} placeholder="500 or -500" className="input" data-autofocus /></label>
            <button type="submit" className="btn-primary" disabled={busy || !change}>Apply</button>
          </div>
          <p className="mt-1.5 text-[13px] text-ink-400">They have {num(balance)} {currencyName(currency)}{change ? `, and will have ${num(Math.max(0, balance + change))}` : ''}.</p>
        </form>
        <form className={row} onSubmit={async e => { e.preventDefault(); if (newXp && await run(() => post(`/players/${player.id}/xp`, { Amount: newXp, Reason: 'admin_grant' }), `Added ${num(newXp)} XP.`)) setXp(''); }}>
          <label className="block"><span className="label mb-1 block">Add XP (they have {num(player.xp)})</span>
            <input inputMode="numeric" value={xp} onChange={e => setXp(e.target.value)} placeholder="1000" className="input" /></label>
          <button type="submit" className="btn-primary" disabled={busy || !newXp || newXp < 1}>Add</button>
        </form>
        <form className={row} onSubmit={async e => { e.preventDefault(); if (newLevel) await run(() => post(`/players/${player.id}/level`, { Level: newLevel }), `Is level ${newLevel} now.`); }}>
          <label className="block"><span className="label mb-1 block">Level (their XP moves to match)</span>
            <input inputMode="numeric" value={level} onChange={e => setLevel(e.target.value)} className="input" /></label>
          <button type="submit" className="btn-primary" disabled={busy || !newLevel || newLevel < 1 || newLevel === player.level}>Set</button>
        </form>
      </div>
    </Modal>
  );
}

function ItemsDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  const [item, setItem] = useState('');
  const [count, setCount] = useState('1');
  const n = Number(count);
  return (
    <Modal title={`Unlock items for ${nameOf(player)}`} open onClose={onClose} footer={<button type="button" className="btn-secondary" onClick={onClose}>Done</button>}>
      <div className="divide-y divide-ink-800">
        {alert}
        <div className="flex flex-wrap items-center justify-between gap-3 pb-4">
          <div className="min-w-0 flex-1 basis-60"><b>Every item</b><p className="text-[13px] text-ink-400">All clothes, hair dyes and store items. Items they have stay. The wardrobe in the game shows about 120 at a time.</p></div>
          <button type="button" className="btn-secondary" disabled={busy} onClick={() => run(() => api(`/players/${player.id}/inventory/unlock-all`, { method: 'POST', timeoutMs: 60_000 }), 'Owns every item now.')}>Unlock all</button>
        </div>
        <div className="flex flex-wrap items-center justify-between gap-3 py-4">
          <div className="min-w-0 flex-1 basis-60"><b>Every cheer</b><p className="text-[13px] text-ink-400">One of each kind, so they can show any cheer badge.</p></div>
          <button type="button" className="btn-secondary" disabled={busy} onClick={() => run(() => post(`/players/${player.id}/cheers/unlock`), 'Has every cheer now.')}>Unlock cheers</button>
        </div>
        <form className="pt-4" onSubmit={async e => { e.preventDefault(); if (await run(() => post(`/players/${player.id}/inventory/grant`, { ItemId: item.trim(), Quantity: n }), 'Item added.')) setItem(''); }}>
          <b>One item, by its id</b>
          <p className="mb-2 text-[13px] text-ink-400">Goes straight into their inventory, without a gift box.</p>
          <div className="grid items-end gap-2 sm:grid-cols-[1fr_90px_auto]">
            <label className="block"><span className="label mb-1 block">Item id</span><input value={item} onChange={e => setItem(e.target.value)} className="input font-mono text-xs" /></label>
            <label className="block"><span className="label mb-1 block">How many</span><input inputMode="numeric" value={count} onChange={e => setCount(e.target.value)} className="input" /></label>
            <button type="submit" className="btn-primary" disabled={busy || !item.trim() || !Number.isInteger(n) || n < 1 || n > 1000}>Add</button>
          </div>
        </form>
      </div>
    </Modal>
  );
}

interface PendingGift {
  id: number;
  avatarItemType: number | null;
  avatarItemDescOrHairDyeDesc: string;
  currencyType: number;
  currency: number;
  xp: number;
  level: number;
  message: string;
  isValid: boolean;
  isGifted: boolean;
  createdAt: string;
}

function GiftsDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  const [gifts, setGifts] = useState<PendingGift[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [clearing, setClearing] = useState(false);
  const load = () => get<PendingGift[]>(`/players/${player.id}/gifts`).then(g => { setGifts(g); setError(null); }).catch(e => setError((e as Error).message));
  useEffect(() => { void load(); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const inside = (g: PendingGift) => [
    g.avatarItemDescOrHairDyeDesc && 'an item',
    g.currency > 0 && `${num(g.currency)} ${currencyName(g.currencyType)}`,
    g.xp > 0 && `${num(g.xp)} XP`,
    g.level > 0 && `level ${g.level}`,
  ].filter(Boolean).join(', ') || 'Nothing';
  // The game shows neither of these, so they sit here until deleted.
  const stuck = (g: PendingGift) => g.isGifted || !g.isValid || inside(g) === 'Nothing';
  return (
    <Modal title={`Unopened gifts of ${nameOf(player)}`} open onClose={onClose} footer={<>
      {gifts && gifts.length > 1 && <button type="button" className="btn-warn mr-auto" disabled={busy} onClick={() => setClearing(true)}>Delete all {gifts.length}…</button>}
      <button type="button" className="btn-secondary" onClick={onClose}>Done</button>
    </>}>
      {alert}
      {error && <p role="alert" className="text-danger">Couldn't load the gifts: {error}</p>}
      {!gifts && !error && <p className="text-ink-400">Loading gifts…</p>}
      {gifts?.length === 0 && <p className="text-ink-400">No gifts are waiting for them.</p>}
      <ul className="divide-y divide-ink-800">
        {gifts?.map(g => (
          <li key={g.id} className="flex items-center justify-between gap-3 py-2.5">
            <div>
              <b className="first-letter:uppercase">{inside(g)}</b>{stuck(g) && <span className="badge-junior ml-2">Can't be opened</span>}
              <div className="text-[13px] text-ink-400">{g.message && `“${g.message}”, `}sent {relativeTime(g.createdAt)}</div>
            </div>
            <button type="button" className="btn-warn btn-sm" disabled={busy} aria-label={`Delete the gift with ${inside(g)}`} onClick={async () => { await run(() => del(`/gifts/${g.id}`), 'Gift deleted.'); void load(); }}>Delete</button>
          </li>
        ))}
      </ul>
      <Confirm
        open={clearing}
        onClose={() => setClearing(false)}
        title="Delete all unopened gifts"
        body={`${plural(gifts?.length ?? 0, 'gift')} for ${nameOf(player)} will be gone. What they opened already stays theirs.`}
        confirmLabel="Delete gifts"
        destructive
        onConfirm={async () => { await run(() => post(`/players/${player.id}/gifts/clear`), 'Unopened gifts deleted.'); void load(); }}
      />
    </Modal>
  );
}

function AvatarDialog({ player, onClose }: ToolProps) {
  const { busy, alert, run } = useRun(player);
  return (
    <Modal title={`Reset the avatar of ${nameOf(player)}`} open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy} data-autofocus>Cancel</button>
      <button type="button" className="btn-danger" disabled={busy} onClick={async () => { if (await run(() => post(`/players/${player.id}/avatar/reset`), 'Avatar reset.')) onClose(); }}>{busy ? 'Working…' : 'Reset avatar'}</button>
    </>}>
      {alert}
      <p className="text-ink-200">They go back to the starter outfit and <b>lose every clothing item they own</b>. This can't be undone.</p>
      <p className="mt-2 text-ink-200">It helps when the game crashes while loading their avatar.</p>
    </Modal>
  );
}

function DeleteDialog({ player, onClose, onDeleted }: ToolProps & { onDeleted: () => void }) {
  const { busy, alert, run } = useRun(player);
  const [username, setUsername] = useState('');
  const [reason, setReason] = useState('');
  const blocked = player.id === 1 ? "The system account can't be deleted." : player.isAdmin ? "Admins can't be deleted. Remove the admin role first." : null;
  const remove = async (e: React.FormEvent) => {
    e.preventDefault();
    if (username.trim() !== player.username) return;
    const ok = await run(() => del(`/players/${player.id}`, {
      ConfirmUsername: username.trim(), ConfirmPhrase: `DELETE ${player.id}`, Reason: reason.trim() || null,
    }), 'Account deleted.');
    if (ok) { onClose(); onDeleted(); }
  };
  return (
    <Modal title={`Delete the account of ${nameOf(player)}`} open size="sm" onClose={onClose} busy={busy} footer={<>
      <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="submit" form="delete-account" className="btn-danger" disabled={busy || !!blocked || username.trim() !== player.username}>{busy ? 'Deleting…' : 'Delete account'}</button>
    </>}>
      <form id="delete-account" onSubmit={remove} className="space-y-4">
        {alert}
        {blocked ? <p>{blocked}</p> : <>
          <p className="text-ink-200">Their account, items, messages and friends are gone for good. Rooms, inventions and clubs they made stay, under the system account.</p>
          <label className="block">
            <span className="label mb-1 block">Type <b>{player.username}</b> to confirm</span>
            <input value={username} onChange={e => setUsername(e.target.value)} autoComplete="off" spellCheck={false} className="input" />
          </label>
          <label className="block">
            <span className="label mb-1 block">Why (optional, for other admins)</span>
            <input value={reason} onChange={e => setReason(e.target.value)} className="input" />
          </label>
        </>}
      </form>
    </Modal>
  );
}
