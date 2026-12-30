// A titled panel.
export function Panel({ title, aside, children, className = '' }: {
  title: React.ReactNode;
  aside?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
}) {
  return (
    <section className={`card px-4 py-3.5 sm:px-[18px] ${className}`}>
      <div className="mb-2.5 flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1.5">
        <h2>{title}</h2>
        {aside && <div className="text-[13px] text-ink-400">{aside}</div>}
      </div>
      {children}
    </section>
  );
}

export function Loading({ what }: { what: string }) {
  return <div role="status" className="px-4 py-10 text-center text-[13px] text-ink-400">Loading {what}…</div>;
}
