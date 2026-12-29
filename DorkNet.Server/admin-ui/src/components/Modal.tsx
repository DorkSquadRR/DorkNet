import { useEffect, useId, useRef } from 'react';
import { createPortal } from 'react-dom';
import { X } from './Icons';

interface Props {
  title: string;
  open: boolean;
  onClose: () => void;
  // Something is running that closing wouldn't stop: Escape, the X and a
  // press outside wait for it, like the Cancel button.
  busy?: boolean;
  children: React.ReactNode;
  // Wider for dense edit forms (e.g. a store item with its picture).
  size?: 'sm' | 'md' | 'lg' | 'xl';
  // Sticky action bar at the bottom — pass buttons here so the form
  // body can scroll but the actions stay visible on small screens.
  footer?: React.ReactNode;
}

const FOCUSABLE = 'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), summary, [tabindex]:not([tabindex="-1"])';

// Open dialogs, topmost last: a confirmation can sit over an editor, and
// only the topmost one answers the keyboard. `before` had the focus when it
// opened.
interface Open { before: HTMLElement | null }
const stack: Open[] = [];
let pageOverflow = '';

// What every dialog needs: focus moves in, Tab stays in, Escape closes the
// topmost one, and focus goes back where it was.
export function useDialog(open: boolean, onClose: () => void) {
  const box = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  close.current = onClose;
  useEffect(() => {
    if (!open) return;
    const me: Open = { before: document.activeElement as HTMLElement | null };
    stack.push(me);
    const el = box.current;
    if (el && !el.contains(document.activeElement)) {
      const target = el.querySelector<HTMLElement>('[data-autofocus]')
        ?? el.querySelector<HTMLElement>('[data-dialog-body] :is(input:not([type=checkbox]):not([type=radio]), select, textarea)')
        ?? el;
      target.focus();
    }
    const onKey = (e: KeyboardEvent) => {
      if (stack[stack.length - 1] !== me) return;
      if (e.key === 'Escape') { e.preventDefault(); close.current(); return; }
      if (e.key !== 'Tab' || !el) return;
      const items = [...el.querySelectorAll<HTMLElement>(FOCUSABLE)].filter(i => i.offsetParent !== null);
      if (items.length === 0) { e.preventDefault(); return; }
      const [first, last] = [items[0], items[items.length - 1]];
      const now = document.activeElement;
      if (e.shiftKey && (now === first || now === el || !el.contains(now))) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && (now === last || !el.contains(now))) { e.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', onKey);
    if (stack.length === 1) {
      pageOverflow = document.body.style.overflow;
      document.body.style.overflow = 'hidden';
    }
    return () => {
      document.removeEventListener('keydown', onKey);
      const at = stack.indexOf(me);
      stack.splice(at, 1);
      if (stack.length === 0) document.body.style.overflow = pageOverflow;
      // One that closes under another leaves the focus alone, and the one
      // above gives it back later instead of to something that is gone.
      const above = stack[at];
      if (!above) { if (me.before?.isConnected) me.before.focus({ preventScroll: true }); }
      else if (!above.before?.isConnected) above.before = me.before;
    };
  }, [open]);
  return box;
}

export function Modal({ title, open, onClose, busy = false, children, size = 'md', footer }: Props) {
  const close = () => { if (!busy) onClose(); };
  const box = useDialog(open, close);
  const titleId = useId();
  if (!open) return null;
  const sizeClass = { sm: 'max-w-md', md: 'max-w-lg', lg: 'max-w-2xl', xl: 'max-w-4xl' }[size];
  // Big dialogs take the whole screen on a phone; small ones (confirmations)
  // stay a centred box.
  const fullOnPhone = size === 'lg' || size === 'xl';

  // A press that starts inside and ends on the backdrop is a text selection,
  // not a wish to close.
  return createPortal(
    <div
      className={`workspace fixed inset-0 z-40 flex items-center justify-center bg-[rgb(25_20_50/0.55)] sm:px-4 sm:py-6 ${fullOnPhone ? '' : 'px-4 py-6'}`}
      onMouseDown={e => { if (e.target === e.currentTarget) close(); }}
      onClick={e => e.stopPropagation()}
    >
      <div
        ref={box}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={`flex w-full flex-col bg-ink-950 shadow-float outline-none sm:h-auto sm:max-h-full sm:rounded-lg ${
          fullOnPhone ? 'h-full' : 'max-h-full rounded-lg'
        } ${sizeClass}`}
      >
        <div className="flex items-center justify-between gap-3 border-b border-ink-800 px-4 py-3 sm:px-5">
          <h2 id={titleId} className="text-base">{title}</h2>
          <button type="button" onClick={close} disabled={busy} className="-mr-1.5 rounded-md p-1.5 text-ink-400 hover:bg-ink-850 hover:text-ink-50 disabled:opacity-40" aria-label="Close">
            <X className="size-[18px]" />
          </button>
        </div>
        <div data-dialog-body className="min-h-0 flex-1 overflow-y-auto px-4 py-4 sm:px-5">{children}</div>
        {footer && <div className="flex flex-wrap items-center justify-end gap-2 border-t border-ink-800 px-4 py-3 sm:px-5">{footer}</div>}
      </div>
    </div>,
    document.body,
  );
}
