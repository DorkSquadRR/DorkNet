export type StatusKind = 'ok' | 'warn' | 'bad' | 'off';

// Written out in full: the build only keeps class names it can read in the source.
export const STATUS_CLASS: Record<StatusKind, string> = {
  ok: 'status status-ok', warn: 'status status-warn', bad: 'status status-bad', off: 'status status-off',
};

// A state shown by shape, colour and word together, so it still reads
// without colour: circle, tilted square, square, hollow circle.
export function Status({ kind, children, className = '' }: { kind: StatusKind; children: React.ReactNode; className?: string }) {
  return <span className={`${STATUS_CLASS[kind]} ${className}`}>{children}</span>;
}
