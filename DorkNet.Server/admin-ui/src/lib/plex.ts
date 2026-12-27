import { api, ApiError } from './api';

// Plex answers through the server, and picking a server tries every address
// it has, so these wait longer than the panel's own requests.
export const PLEX_WAIT = 40_000;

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
// `all` also covers libraries added later.
export interface PlexLibraries { all: boolean; items: PlexLibrary[] }
export interface PlexUser { id: string; name: string; hasPin: boolean }

export const startSignIn = () => api<PlexSignIn>('/plex/sign-in', { method: 'POST', timeoutMs: PLEX_WAIT });
export const checkSignIn = (id: string) =>
  api<{ state: 'waiting' | 'done' | 'expired' }>('/plex/sign-in/check', { method: 'POST', body: { Id: id }, timeoutMs: PLEX_WAIT });
export const signOut = () => api('/plex', { method: 'DELETE' });
export const chooseServer = (id: string) => api<PlexStatus>('/plex/server', { method: 'PUT', body: { Id: id }, timeoutMs: PLEX_WAIT });
export const shareLibraries = (ids: string[] | null) => api('/plex/libraries', { method: 'PUT', body: { Ids: ids }, timeoutMs: PLEX_WAIT });
export const recordAs = (user: string | null, pin: string | null) =>
  api<PlexStatus>('/plex/watcher', { method: 'PUT', body: { User: user, Pin: pin }, timeoutMs: PLEX_WAIT });

// The short code of a refusal, such as "pin-wrong". Its sentence is the
// error's message.
export function refusal(e: unknown): string | null {
  const body = e instanceof ApiError ? e.body as { Error?: unknown } | null | undefined : null;
  return typeof body?.Error === 'string' ? body.Error : null;
}
