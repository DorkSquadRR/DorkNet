import { Link } from 'react-router';
import { currencyName, num } from './format';

// The admin log stores a short code and a compact reason; this turns them
// into the sentence a person would write.

type Names = Record<string, string> | undefined;

export interface Entry {
  action: string;
  targetType: string;
  targetId: string;
  targetName: string | null;
  reason: string | null;
}

export function PlayerLink({ id, name }: { id: string | number; name?: string | null }) {
  return <Link to={`/players/${id}`} className="font-medium hover:underline">{name || `player #${id}`}</Link>;
}
export function RoomLink({ id, name }: { id: string | number; name?: string | null }) {
  return <Link to={`/rooms/${id}`} className="font-medium hover:underline">{name || `room #${id}`}</Link>;
}

const LEVELS = ['a co-owner', 'a moderator', 'a host'];
const field = (reason: string, key: string) => new RegExp(`\\b${key}=(\\S+)`).exec(reason)?.[1];

// Actions that need nothing but their name.
const PLAIN: Record<string, string> = {
  signups_disabled: 'stopped new accounts',
  signups_enabled: 'allowed new accounts again',
  global_friends_enabled: 'made everyone friends',
  global_friends_disabled: 'went back to real friend lists',
  all_avatar_items_enabled: 'gave everyone every avatar item',
  all_avatar_items_disabled: 'went back to owned avatar items',
  profanity_filter_disabled: 'turned the profanity filter off',
  profanity_filter_enabled: 'turned the profanity filter on',
  youtube_disabled: 'turned YouTube on video players off',
  youtube_enabled: 'turned YouTube on video players on',
  room_blob_version_clamp_disabled: 'stopped opening rooms saved by newer clients',
  room_blob_version_clamp_enabled: 'allowed rooms saved by newer clients',
  weekly_challenges_updated: 'changed the weekly challenges',
  play_menu_tags_updated: 'changed the Play menu tags',
  rec_center_doors_updated: 'changed the Rec Center doors',
  base_rooms_updated: 'changed the base rooms',
  set_charades_bindings: 'chose which Charades words are used',
  delete_charades_list: 'deleted a Charades word list',
  set_community_board: 'changed the community board',
  cb_insta_upload: 'added a community board picture',
  cb_video_upload: 'added a community board video',
  cb_videothumb_upload: 'added a community board video picture',
  store_item_image_upload: 'uploaded a store picture',
  loading_tip_upload: 'uploaded a loading tip picture',
  signup_code_revoked: 'revoked a sign-up code',
  wipe_import_targets: 'cleared earlier imported rooms',
  purge_inventions: 'deleted imported inventions',
  wipe_leaderboard_channel: 'cleared a leaderboard',
  leaderboard_meta_upsert: 'changed how a leaderboard is shown',
  leaderboard_meta_remove: 'removed a leaderboard',
  plex_sign_out: 'signed out of Plex',
};

export function activitySentence(e: Entry, names: { players?: Names; rooms?: Names } = {}): React.ReactNode {
  const why = e.reason ?? '';
  if (PLAIN[e.action]) return PLAIN[e.action];
  const player = <PlayerLink id={e.targetId} name={e.targetName} />;
  const room = <RoomLink id={e.targetId} name={e.targetName} />;
  const who = (key: string) => {
    const id = field(why, key);
    return id ? <PlayerLink id={id} name={names.players?.[id]} /> : 'someone';
  };
  const where = (key: string) => {
    const id = field(why, key);
    return id ? <RoomLink id={id} name={names.rooms?.[id]} /> : 'a room';
  };
  const change = / -> /.test(why) ? why.split(' -> ') : null;

  switch (e.action) {
    case 'ban_player': return <>banned {player}</>;
    case 'unban_player': return <>lifted the ban on {player}</>;
    case 'kick_player': return <>kicked {player}</>;
    case 'promote_admin': return <>made {player} an admin</>;
    case 'demote_admin': return <>removed {player} as an admin</>;
    case 'delete_player': return <>deleted the account {e.targetName ?? `#${e.targetId}`}</>;
    case 'delete_note': return <>deleted a note about {player}</>;
    case 'force_join': return <>moved {player} to {where('room')}</>;
    case 'grant_currency': {
      const amount = Number(field(why, 'amount'));
      const kind = currencyName(Number(field(why, 'type')));
      return amount < 0
        ? <>took {num(-amount)} {kind} from {player}</>
        : <>gave {player} {num(amount)} {kind}</>;
    }
    case 'grant_xp': return <>gave {player} {num(Number(field(why, 'amount')))} XP</>;
    case 'grant_item': return <>gave {player} an item</>;
    case 'send_gift': return <>sent {player} a gift</>;
    case 'clear_gifts': return <>cleared the unopened gifts of {player}</>;
    case 'delete_gift': return <>deleted a gift for {who('recipient')}</>;
    case 'set_level': return change ? <>changed the level of {player} from {change[0]} to {change[1]}</> : <>changed the level of {player}</>;
    case 'set_username': return change ? <>changed the username of {player} from {change[0]} to {change[1]}</> : <>changed the username of {player}</>;
    case 'set_display_name': return <>changed the display name of {player} to {why}</>;
    case 'set_password': return <>reset the password of {player}</>;
    case 'set_flags': return <>changed the badges and access of {player}</>;
    case 'set_avatar': return <>changed the outfit of {player}</>;
    case 'reset_avatar': return <>reset the avatar of {player}</>;
    case 'unlock_all_items': return <>gave {player} every item</>;
    case 'unlock_cheers': return <>unlocked every cheer for {player}</>;
    case 'set_leaderboard_score': return <>set a leaderboard score for {player} in {where('room')}</>;
    case 'delete_leaderboard_score': return <>removed a leaderboard score of {player} in {where('room')}</>;
    case 'resolve_report': return e.targetName ? <>closed a report about {e.targetName}</> : 'closed a report';
    case 'instance_close': {
      const kicked = Number(field(why, 'kicked')) || 0;
      return <>closed {where('room')} with {kicked} {kicked === 1 ? 'player' : 'players'} inside</>;
    }
    case 'instance_pull': return <>moved {who('player')} to {where('room')}</>;
    case 'delete_room': return <>archived {room}</>;
    case 'restore_room': return <>restored {room}</>;
    case 'hard_delete_room': return <>deleted the room {/name=(.*?) reason=/.exec(why)?.[1] ?? `#${e.targetId}`} for good</>;
    case 'import_room': return <>imported {room}</>;
    case 'mirror_htr': return <>copied sound files for {room}</>;
    case 'update_room_props': return <>changed {room}</>;
    case 'update_subroom_maxplayers': return <>changed how many players fit in {room}</>;
    case 'enable_subroom_blob': return <>switched the saved version of {room}</>;
    case 'reset_subroom_blob': return <>put {room} back to its original version</>;
    case 'upload_subroom_blob': return <>uploaded a version of {room}</>;
    case 'room_role_add': return <>made {who('player')} {LEVELS[Number(field(why, 'role'))] ?? 'a helper'} of {room}</>;
    case 'room_role_remove': return <>removed {who('player')} as {LEVELS[Number(field(why, 'role'))] ?? 'a helper'} of {room}</>;
    case 'room_transfer_owner': return <>gave {room} from {who('from')} to {who('to')}</>;
    case 'broadcast': {
      const [, minutes, message] = /^\[maintenance in (-?\d+) min\] ?([\s\S]*)$/.exec(why) ?? [];
      if (minutes === undefined) return 'announced to everyone online';
      return Number(minutes) > 0 ? `announced maintenance in ${minutes} min${message ? '' : ', without a message'}` : 'cancelled the maintenance countdown';
    }
    case 'ipban_add': return <>banned the address {why.split(' until ')[0]}</>;
    case 'ipban_remove': return <>lifted the ban on the address {why}</>;
    case 'gameconfigs_updated': return why === 'circuitsv2-limits' ? 'changed the circuit limits' : 'changed the game settings';
    case 'signup_code_created': return why ? <>created a sign-up code for {why}</> : 'created a sign-up code';
    case 'change_store_items': {
      const name = /\bname=(.*)$/.exec(why)?.[1] || 'an item';
      const [active, price, shelf, until] = ['active', 'price', 'shelf', 'until'].map(k => field(why.split(' name=')[0], k));
      if (active) return <>{active === '1' ? `put ${name} on sale` : `hid ${name} from the store`}</>;
      if (price) return <>set the price of {name} to {num(Number(price))} {currencyName(Number(field(why, 'currency')))}</>;
      if (shelf) return <>changed where {name} is sold</>;
      if (until) return <>{until === 'none' ? `took the end date off ${name}` : `set an end date for ${name}`}</>;
      return <>changed {name} in the store</>;
    }
    case 'create_store_item': return <>added {why} to the store</>;
    case 'update_store_item': return <>changed {why} in the store</>;
    case 'delete_store_item': return <>deleted {why} from the store</>;
    case 'create_loading_tip': return <>added the loading tip “{why}”</>;
    case 'update_loading_tip': return <>changed the loading tip “{why}”</>;
    case 'delete_loading_tip': return <>deleted the loading tip “{why}”</>;
    case 'create_charades_list': return <>added the Charades list “{why}”</>;
    case 'update_charades_list': return <>changed the Charades list “{why}”</>;
    case 'plex_sign_in': return why ? <>connected the Plex account {why}</> : 'connected Plex';
    case 'plex_server': return <>chose the Plex server {why}</>;
    case 'plex_libraries': return why === 'all' ? 'let players browse every Plex library' : <>let players browse these Plex libraries: {why}</>;
    case 'plex_watcher': return why === 'nobody' ? 'stopped recording Plex watching' : <>recorded Plex watching as {why}</>;
    case 'import_charades_list': return <>imported words into the Charades list “{why}”</>;
    default: return `${e.action.replaceAll('_', ' ')}${e.targetName ? `: ${e.targetName}` : ''}`;
  }
}

// The part of the reason a person typed, or detail worth keeping; the rest
// is already in the sentence.
const TYPED = new Set(['ban_player', 'unban_player', 'kick_player', 'delete_room', 'resolve_report', 'delete_note', 'update_room_props']);
export function activityNote(e: Entry): string | null {
  const why = e.reason?.trim();
  if (!why) return null;
  if (TYPED.has(e.action)) return why;
  if (e.action === 'delete_player') return why.split(';')[0].trim() || null;
  if (e.action === 'broadcast') return why.replace(/^\[maintenance in -?\d+ min\] ?/, '') || null;
  return null;
}
