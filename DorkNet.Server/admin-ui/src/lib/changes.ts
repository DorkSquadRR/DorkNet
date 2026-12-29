import { useEffect, useRef } from 'react';

// A kick from the search box should show on whichever page is open. Actions
// announce that something changed and pages that show it read again.
const listeners = new Set<() => void>();

export function announceChange(): void {
  listeners.forEach(fn => fn());
}

export function useChanges(fn: () => void): void {
  const latest = useRef(fn);
  latest.current = fn;
  useEffect(() => {
    const run = () => latest.current();
    listeners.add(run);
    return () => { listeners.delete(run); };
  }, []);
}
