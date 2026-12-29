interface Props {
  title?: string;
  blurb?: React.ReactNode;
  cta?: React.ReactNode;
  className?: string;
}

// Shown where a list would be when it has nothing in it.
export function Empty({ title = 'Nothing here', blurb, cta, className = 'py-10' }: Props) {
  return (
    <div className={`flex flex-col items-center justify-center gap-1 px-4 text-center ${className}`}>
      <div className="font-semibold text-ink-100">{title}</div>
      {blurb && <div className="max-w-sm text-[13px] text-ink-400">{blurb}</div>}
      {cta && <div className="mt-3">{cta}</div>}
    </div>
  );
}
