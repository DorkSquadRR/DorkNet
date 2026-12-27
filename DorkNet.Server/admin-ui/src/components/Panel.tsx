// A titled panel. `flush` leaves out the side padding for tables, which
// bring their own.
export function Panel({ title, aside, children, flush, className = '', id }: {
  title?: React.ReactNode;
  aside?: React.ReactNode;
  children: React.ReactNode;
  flush?: boolean;
  className?: string;
  id?: string;
}) {
  return (
    <section id={id} className={`card ${flush ? 'pt-3.5' : 'px-4 py-3.5 sm:px-[18px]'} ${className}`}>
      {(title || aside) && (
        <div className={`mb-2.5 flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1.5 ${flush ? 'px-4 sm:px-[18px]' : ''}`}>
          {title && <h2>{title}</h2>}
          {aside && <div className="text-[13px] text-ink-400">{aside}</div>}
        </div>
      )}
      {children}
    </section>
  );
}

// Something couldn't be read. Keeps the way to try again next to it.
export function LoadError({ what, error, onRetry, className = '' }: {
  what: string;
  error: string;
  onRetry?: () => void;
  className?: string;
}) {
  return (
    <div role="alert" className={`flex flex-wrap items-center gap-3 rounded-lg bg-[rgb(var(--danger-tint))] px-4 py-2.5 text-[13.5px] text-danger ${className}`}>
      <span className="min-w-0 flex-1">Couldn't load {what}: {error}</span>
      {onRetry && <button type="button" onClick={onRetry} className="btn-secondary btn-sm">Try again</button>}
    </div>
  );
}

export function Loading({ what }: { what: string }) {
  return <div className="px-4 py-10 text-center text-[13px] text-ink-400">Loading {what}…</div>;
}
