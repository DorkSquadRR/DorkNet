import { useEffect, useRef } from 'react';

// Narrow screens scroll the tab strips sideways. This keeps the active item
// of a strip visible, for example after opening a link to its last tab or narrowing the window. It
// moves only the strip itself, never the page.
export function useActiveInView<E extends HTMLElement>(active: string) {
  const strip = useRef<E>(null);
  useEffect(() => {
    const reveal = () => {
      const box = strip.current;
      const item = box?.querySelector<HTMLElement>('[aria-current], [aria-selected="true"]');
      if (!box || !item) return;
      const b = box.getBoundingClientRect();
      const i = item.getBoundingClientRect();
      if (i.left < b.left) box.scrollLeft -= b.left - i.left + 16;
      else if (i.right > b.right) box.scrollLeft += i.right - b.right + 16;
    };
    reveal();
    // The labels change width when the web font arrives.
    let stale = false;
    const resize = new ResizeObserver(reveal);
    if (strip.current) resize.observe(strip.current);
    void document.fonts.ready.then(() => { if (!stale) reveal(); });
    return () => { stale = true; resize.disconnect(); };
  }, [active]);
  return strip;
}
