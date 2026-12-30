export interface Stat { label: string; value: string; title?: string }

// A row of numbers split by thin lines, like the admin panel's server state.
// The negative margins hide the lines along the outer edge.
export function Stats({ items, className = 'grid-cols-2 sm:grid-cols-4' }: { items: Stat[]; className?: string }) {
  return (
    <div className="overflow-hidden rounded-b-lg border-t border-ink-800">
      <dl className={`-ml-px -mt-px grid ${className}`}>
        {items.map(s => (
          <div key={s.label} title={s.title} className="flex flex-col-reverse justify-end border-l border-t border-ink-800 px-4 py-3 sm:px-[18px]">
            <dt className="text-[13px] text-ink-400">{s.label}</dt>
            <dd className="text-lg font-bold leading-tight">{s.value}</dd>
          </div>
        ))}
      </dl>
    </div>
  );
}
