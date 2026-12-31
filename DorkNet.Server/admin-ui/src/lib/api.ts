import { clearSession, getToken, notifyAuthChange } from './auth';

const API_BASE = '/api/admin/v1';

export class ApiError extends Error {
  constructor(public status: number, message: string, public body?: unknown) {
    super(message);
    this.name = 'ApiError';
  }
}

// The short code of a refusal, such as "pin-wrong". Its sentence is the
// error's message.
export function errorCode(e: unknown): string | null {
  const body = e instanceof ApiError ? e.body as { Error?: unknown } | null | undefined : null;
  return typeof body?.Error === 'string' ? body.Error : null;
}

export interface ApiOptions extends Omit<RequestInit, 'body'> {
  body?: unknown;
  timeoutMs?: number;
  // For multipart/form-data uploads — pass the FormData and skip JSON encoding.
  formData?: FormData;
}

export async function api<T = unknown>(path: string, opts: ApiOptions = {}): Promise<T> {
  const headers = new Headers(opts.headers ?? {});
  const token = getToken();
  if (token) headers.set('Authorization', `Bearer ${token}`);

  let body: BodyInit | undefined;
  if (opts.formData) {
    body = opts.formData;
  } else if (opts.body !== undefined && opts.body !== null) {
    if (typeof opts.body === 'string') {
      body = opts.body;
    } else {
      headers.set('Content-Type', 'application/json');
      body = JSON.stringify(opts.body);
    }
  }

  // The timeout covers the whole exchange, body included: a response that
  // stalls after its headers must still reject, or callers wait forever.
  const timeoutMs = opts.timeoutMs ?? 15000;
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  let res: Response | undefined;
  try {
    res = await fetch(API_BASE + path, {
      ...opts,
      headers,
      body,
      signal: controller.signal,
    });
    return await readResponse<T>(res);
  } catch (err) {
    if ((err as Error).name === 'AbortError') {
      // A write that got no complete answer may still have been applied, so
      // say so: repeating a currency grant or a broadcast would double it.
      const write = (opts.method ?? 'GET').toUpperCase() !== 'GET';
      const message = !write ? 'The server took too long to answer.'
        : res?.ok ? 'The server accepted this, but its reply was cut off. Check the result before trying again.'
        : 'The server took too long to answer. This may still have gone through, so check the result before trying again.';
      throw new ApiError(res?.status ?? 0, message);
    }
    throw err;
  } finally {
    clearTimeout(timer);
  }
}

// Short codes the server answers with, in words.
const CODES: Record<string, string> = {
  player_not_found: "That account doesn't exist any more.",
  room_not_found: "That room doesn't exist any more.",
  instance_not_active: 'That room has just emptied.',
  note_not_found: 'That note is already gone.',
};

async function readResponse<T>(res: Response): Promise<T> {
  if (res.status === 401) {
    clearSession();
    notifyAuthChange();
    throw new ApiError(401, 'Unauthorized — sign in again');
  }
  if (!res.ok) {
    let message = `${res.status} ${res.statusText}`.trim();
    let bodyJson: unknown;
    const text = await res.text();
    try {
      bodyJson = JSON.parse(text);
      const err = bodyJson as { error?: string; error_description?: string; message?: string; Message?: string } | string;
      if (typeof err === 'string') message = err;
      else if (err?.message ?? err?.Message) message = (err.message ?? err.Message)!;
      else if (err?.error) message = CODES[err.error] ?? err.error + (err.error_description ? ` (${err.error_description})` : '');
    } catch {
      // Many refusals are one plain sentence; an error page isn't.
      if (text.length > 0 && text.length < 200 && !text.includes('<')) message = text;
    }
    throw new ApiError(res.status, message, bodyJson);
  }

  if (res.status === 204) return undefined as T;
  const ct = res.headers.get('content-type') ?? '';
  if (ct.includes('application/json')) {
    const raw = await res.json();
    return camelizeKeys(raw) as T;
  }
  return (await res.text()) as T;
}

// Server responses are PascalCase because Program.cs sets
// PropertyNamingPolicy=null project-wide (the old Rec Room watch
// depends on exact wire keys). The admin SPA is the only place we
// control both ends, so we camelCase on ingress so TS code stays
// idiomatic. Outbound POST bodies don't need the inverse — ASP.NET
// Core's JSON binder has PropertyNameCaseInsensitive=true by default,
// so camelCase request fields bind to PascalCase record properties
// fine.
function camelizeKey(s: string): string {
  if (s.length === 0) return s;
  // Leave already-lower (OAuth-style snake_case keys like access_token)
  // and single-character keys alone — only flip the leading capital.
  return s[0] === s[0].toLowerCase() ? s : s[0].toLowerCase() + s.slice(1);
}

function camelizeKeys(input: unknown): unknown {
  if (Array.isArray(input)) return input.map(camelizeKeys);
  if (input !== null && typeof input === 'object') {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(input as Record<string, unknown>)) {
      out[camelizeKey(k)] = camelizeKeys(v);
    }
    return out;
  }
  return input;
}

// Convenience shorthands so callers don't have to spell out the options object.
export const get  = <T = unknown>(path: string)              => api<T>(path);
export const post = <T = unknown>(path: string, body?: unknown) => api<T>(path, { method: 'POST', body });
export const put  = <T = unknown>(path: string, body?: unknown) => api<T>(path, { method: 'PUT',  body });
export const del  = <T = unknown>(path: string, body?: unknown) => api<T>(path, { method: 'DELETE', body });

// Upload progress callback fires repeatedly during the request body
// send (request bytes), then once with {total, loaded: total} just
// before the server starts processing. fetch() doesn't expose request
// progress at all, so we fall back to XHR for this one helper.
export interface UploadProgress { loaded: number; total: number; percent: number }

// Chunk size for chunked uploads. Cloudflare's free/pro plans cap
// request bodies at 100 MB end-to-end (Tunnel inherits the same
// limit), so any chunk we send has to stay below that. 50 MB leaves
// generous headroom for the multipart envelope, TLS framing, and
// HTTP/2 stream buffers.
export const ZIP_CHUNK_BYTES = 50 * 1024 * 1024;

export async function uploadWithProgress<T = unknown>(
  path: string,
  formData: FormData,
  onProgress?: (p: UploadProgress) => void,
  timeoutMs = 30 * 60_000,
): Promise<T> {
  const token = getToken();
  return new Promise<T>((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open('POST', '/api/admin/v1' + path, true);
    if (token) xhr.setRequestHeader('Authorization', `Bearer ${token}`);
    xhr.timeout = timeoutMs;
    xhr.responseType = 'text';

    xhr.upload.onprogress = (e) => {
      if (!onProgress) return;
      const total = e.lengthComputable ? e.total : 0;
      const percent = total > 0 ? Math.round((e.loaded / total) * 100) : 0;
      onProgress({ loaded: e.loaded, total, percent });
    };

    xhr.onload = () => {
      if (xhr.status === 401) {
        clearSession();
        notifyAuthChange();
        reject(new ApiError(401, 'Unauthorized — sign in again'));
        return;
      }
      if (xhr.status < 200 || xhr.status >= 300) {
        let msg = `${xhr.status} ${xhr.statusText}`;
        try {
          const body = JSON.parse(xhr.responseText) as { error?: string; message?: string };
          if (body?.error) msg = body.error;
          else if (body?.message) msg = body.message;
        } catch { /* keep status text */ }
        reject(new ApiError(xhr.status, msg));
        return;
      }
      // Parse response with the same camelize behavior as fetch path.
      try {
        const ct = xhr.getResponseHeader('content-type') ?? '';
        if (ct.includes('application/json') && xhr.responseText) {
          const raw = JSON.parse(xhr.responseText);
          resolve(camelizeKeys(raw) as T);
        } else {
          resolve(xhr.responseText as T);
        }
      } catch (e) {
        reject(e);
      }
    };

    xhr.onerror = () => reject(new ApiError(0, 'network error'));
    xhr.ontimeout = () => reject(new ApiError(0, `request timed out (${timeoutMs}ms)`));

    xhr.send(formData);
  });
}

// A file that needs the admin's login, which a plain link can't send.
export async function fetchBlob(path: string): Promise<Blob> {
  const token = getToken();
  try {
    // The timeout counts until the last byte.
    const res = await fetch(API_BASE + path, { headers: token ? { Authorization: `Bearer ${token}` } : {}, signal: AbortSignal.timeout(120_000) });
    return res.ok ? await res.blob() : await readResponse<Blob>(res);
  } catch (e) {
    if ((e as Error).name === 'TimeoutError') throw new ApiError(0, 'The server took too long to answer.');
    throw e;
  }
}

export async function downloadFile(path: string, name: string): Promise<void> {
  const url = URL.createObjectURL(await fetchBlob(path));
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  // Chrome reads the address after click() returns.
  window.setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

// Sends a zip in pieces of ZIP_CHUNK_BYTES and returns its upload id. The
// server keeps the zip until dropUpload, or for some hours.
export async function uploadZip(file: File, onProgress: (p: UploadProgress) => void, signal: AbortSignal): Promise<string> {
  const { uploadId } = await api<{ uploadId: string }>('/rooms/zip-upload-init', {
    method: 'POST',
    body: { FileName: file.name, TotalBytes: file.size },
  });
  try {
    for (let offset = 0; offset < file.size; offset += ZIP_CHUNK_BYTES) {
      signal.throwIfAborted();
      const piece = file.slice(offset, offset + ZIP_CHUNK_BYTES);
      await sendPiece(uploadId, offset, piece, signal, sent => {
        const loaded = Math.min(file.size, offset + sent);
        onProgress({ loaded, total: file.size, percent: Math.round((loaded / file.size) * 100) });
      });
    }
    return uploadId;
  } catch (e) {
    dropUpload(uploadId);
    throw e;
  }
}

export function dropUpload(id: string) {
  // The server drops forgotten uploads by itself, so a failure here is fine.
  void api(`/rooms/zip-upload-abort/${id}`, { method: 'DELETE' }).catch(() => undefined);
}

// fetch() doesn't tell how much was sent, so this is an XHR.
function sendPiece(uploadId: string, offset: number, piece: Blob, signal: AbortSignal, onSent: (bytes: number) => void): Promise<void> {
  return new Promise<void>((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    const stop = () => xhr.abort();
    const done = (act: () => void) => { signal.removeEventListener('abort', stop); act(); };
    xhr.open('POST', `${API_BASE}/rooms/zip-upload-chunk/${uploadId}?offset=${offset}`, true);
    const token = getToken();
    if (token) xhr.setRequestHeader('Authorization', `Bearer ${token}`);
    xhr.setRequestHeader('Content-Type', 'application/octet-stream');
    xhr.timeout = 10 * 60_000;
    xhr.upload.onprogress = e => onSent(e.loaded);
    xhr.onload = () => done(() => {
      if (xhr.status === 401) { clearSession(); notifyAuthChange(); }
      if (xhr.status >= 200 && xhr.status < 300) { onSent(piece.size); resolve(); }
      else reject(new ApiError(xhr.status, xhr.status === 401 ? 'Unauthorized — sign in again' : `${xhr.status} ${xhr.statusText}`.trim()));
    });
    xhr.onerror = () => done(() => reject(new ApiError(0, 'The connection was lost.')));
    xhr.ontimeout = () => done(() => reject(new ApiError(0, 'The server took too long.')));
    xhr.onabort = () => done(() => reject(new DOMException('Stopped', 'AbortError')));
    signal.addEventListener('abort', stop);
    xhr.send(piece);
  });
}
