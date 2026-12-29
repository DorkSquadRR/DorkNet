interface Props {
  title: string;
  // A short fact beside the title, such as a count.
  note?: React.ReactNode;
  // A sentence under it, for pages that need one.
  blurb?: React.ReactNode;
  actions?: React.ReactNode;
}

export function PageHeader({ title, note, blurb, actions }: Props) {
  return (
    <div className="mb-4 flex flex-wrap items-center gap-x-3 gap-y-2.5">
      <h1>{title}</h1>
      {note && <span className="text-[13px] text-ink-400">{note}</span>}
      {actions && <div className="flex max-w-full flex-wrap items-center gap-2 sm:ml-auto">{actions}</div>}
      {blurb && <div className="w-full"><p className="max-w-[72ch] text-[13px] text-ink-400">{blurb}</p></div>}
    </div>
  );
}
