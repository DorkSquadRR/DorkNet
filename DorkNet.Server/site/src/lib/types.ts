// Wire shapes returned by PublicSiteController. All keys are
// camelCase (server uses default ASP.NET serializer for this
// controller; only the legacy game-facing endpoints stick with
// PascalCase to placate LitJson on the watch).

export interface SitePlayerCard {
  id: number;
  username: string;
  displayName: string;
  level: number;
  isAdmin: boolean;
  isDeveloper: boolean;
  isVerified: boolean;
  isJunior: boolean;
  profileImageUrl: string | null;
}

export interface SitePlayerDetail extends SitePlayerCard {
  bio: string;
  xp: number;
  createdAt: string;
  photoCount: number;
  photosTakenCount: number;
  photosOfPlayerCount: number;
  friendCount: number;
  publicRoomCount: number;
}

/** What a link copied in the game leads to (`share/{kind}/{id}`). */
export interface SiteShared {
  kind: 'item' | 'invention' | 'event' | 'friend' | 'meetup' | 'club' | 'room' | 'creator' | 'photo' | 'code';
  name: string;
  description: string | null;
  imageUrl: string | null;
  price: number | null;
  byPlayerId: number | null;
  byName: string | null;
  roomName: string | null;
  startsAt: string | null;
  endsAt: string | null;
}

export interface SitePhotoPlayer {
  id: number;
  username: string;
  displayName: string;
  profileImageUrl: string | null;
}

export interface SitePhoto {
  id: number;
  uploaderPlayerId: number;
  uploaderUsername: string;
  uploaderDisplayName: string;
  uploaderProfileImageUrl: string | null;
  blobName: string;
  imageUrl: string;
  caption: string;
  roomId: number;
  roomName: string;
  taggedPlayers: SitePhotoPlayer[];
  isPublic: boolean;
  cheerCount: number;
  viewCount: number;
  createdAt: string;
}

export interface SiteRoom {
  id: number;
  name: string;
  description: string;
  creatorPlayerId: number;
  isDormRoom: boolean;
  isAGRoom: boolean;
  visitCount: number;
  visitorCount: number;
  cheerCount: number;
  imageUrl: string | null;
}

export interface SiteStats {
  playerCount: number;
  roomCount: number;
  photoCount: number;
  inventionCount: number;
}

// A picture at the width we need. The server sends its address on its own
// image host, which resizes; `sig=p1` is the signing key id baked into the
// patched client.
export function sizedPicture(url: string, width: number, square = false): string {
  return `${url}?width=${width}${square ? '&cropSquare=1' : ''}&sig=p1`;
}
