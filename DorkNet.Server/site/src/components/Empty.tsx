// Shown where a list would be when it has nothing in it.
export function Empty({ title, blurb, className = 'py-10' }: { title: string; blurb?: string; className?: string }) {
  return (
    <div className={`flex flex-col items-center gap-1 px-4 text-center ${className}`}>
      <div className="font-semibold text-ink-100">{title}</div>
      {blurb && <div className="max-w-sm text-[13px] text-ink-400">{blurb}</div>}
    </div>
  );
}
