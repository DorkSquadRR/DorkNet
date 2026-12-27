import { useCallback, useEffect, useRef, useState } from 'react';
import { api, errorCode } from './api';

interface State<T> { path: string | null; data: T | null; error: string | null; code: string | null }

// Reads `path` now and again every `everyMs`, for screens that stay open.
// Unlike useApi it keeps what it has when a read fails, and while the next
// `path` loads (`stale` says so), so a table doesn't blink on every filter.
// A null path reads nothing.
export function useLive<T>(path: string | null, everyMs = 0, timeoutMs?: number) {
  const [state, setState] = useState<State<T>>({ path: null, data: null, error: null, code: null });
  const [loading, setLoading] = useState(path !== null);
  // Answers can arrive out of order: only one newer than what is shown, and
  // for the current path, is used.
  const wanted = useRef(path);
  wanted.current = path;
  const started = useRef(0);
  const applied = useRef(0);
  const running = useRef(0);

  const refresh = useCallback(async () => {
    if (path === null) return;
    const seq = ++started.current;
    running.current++;
    setLoading(true);
    try {
      const data = await api<T>(path, { timeoutMs });
      if (wanted.current === path && seq > applied.current) {
        applied.current = seq;
        setState({ path, data, error: null, code: null });
      }
    } catch (e) {
      if (wanted.current === path && seq === started.current)
        setState(s => ({ path, data: s.path === path ? s.data : null, error: (e as Error).message, code: errorCode(e) }));
    } finally {
      running.current--;
      if (running.current === 0) setLoading(false);
    }
  }, [path, timeoutMs]);

  useEffect(() => { void refresh(); }, [refresh]);
  useEffect(() => {
    if (!everyMs || path === null) return;
    // A hidden tab doesn't need fresh numbers; it reads them on return.
    const tick = () => { if (!document.hidden && running.current === 0) void refresh(); };
    const id = window.setInterval(tick, everyMs);
    document.addEventListener('visibilitychange', tick);
    return () => { window.clearInterval(id); document.removeEventListener('visibilitychange', tick); };
  }, [refresh, everyMs, path]);

  return { data: state.data, error: state.error, code: state.code, loading, stale: state.path !== path, refresh };
}
