export function PageHeader({ title, note, blurb }: { title: string; note?: React.ReactNode; blurb?: React.ReactNode }) {
  return (
    <div className="mb-4">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
        <h1>{title}</h1>
        {note && <span className="text-[13px] text-ink-400">{note}</span>}
      </div>
      {blurb && <p className="mt-1 max-w-[72ch] text-[13px] text-ink-400">{blurb}</p>}
    </div>
  );
}
