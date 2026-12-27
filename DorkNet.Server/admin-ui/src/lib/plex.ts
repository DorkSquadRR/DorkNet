import { api } from './api';

// Plex answers through the server, and picking a server tries every address
// it has, so these wait longer than the panel's own requests.
export const PLEX_WAIT = 40_000;

// `error` is a sentence to show. The server may still work, only slowly.
interface Known { id: string; name: string; error: string | null }

export interface PlexStatus {
  // Where the connection comes from: an account signed in here, the
  // server's own settings (Plex__*), or nowhere.
  source: 'none' | 'environment' | 'account';
  account: { name: string } | null;
  server: Known | null;
  // The Plex user whose history gets what rooms play; null records nothing.
  watcher: Known | null;
}

export interface PlexSignIn { id: string; url: string; expiresAt: string }
export interface PlexServer { id: string; name: string; owned: boolean }
export interface PlexLibrary { id: string; title: string; type: 'movie' | 'show'; shared: boolean }
// `all` also covers libraries added later; `server` is whose they are.
export interface PlexLibraries { server: string; all: boolean; items: PlexLibrary[] }
export interface PlexUser { id: string; name: string; hasPin: boolean }

export const startSignIn = () => api<PlexSignIn>('/plex/sign-in', { method: 'POST', timeoutMs: PLEX_WAIT });
export const checkSignIn = (id: string) =>
  api<{ state: 'waiting' | 'done' | 'expired' }>('/plex/sign-in/check', { method: 'POST', body: { Id: id }, timeoutMs: PLEX_WAIT });
export const signOut = () => api('/plex', { method: 'DELETE' });
export const chooseServer = (id: string) => api<PlexStatus>('/plex/server', { method: 'PUT', body: { Id: id }, timeoutMs: PLEX_WAIT });
// Library ids repeat between servers, so this names the one they were read from.
export const shareLibraries = (server: string, ids: string[] | null) => api('/plex/libraries', { method: 'PUT', body: { Server: server, Ids: ids }, timeoutMs: PLEX_WAIT });
export const recordAs = (user: string | null, pin: string | null) =>
  api<PlexStatus>('/plex/watcher', { method: 'PUT', body: { User: user, Pin: pin }, timeoutMs: PLEX_WAIT });
