import { useState } from 'react';
import { Switch } from '../Switch';

export function SwitchRow({ title, hint, code, checked, onChange }: {
  title: string;
  hint?: React.ReactNode;
  // The name the game knows it by.
  code?: string;
  checked: boolean;
  onChange: (next: boolean) => void;
}) {
  return (
    <div className="flex items-center gap-4 py-2.5">
      <div className="min-w-0 flex-1">
        <div className="font-medium">{title}</div>
        {hint && <div className="text-[13px] text-ink-400">{hint}</div>}
        {code && <Code>{code}</Code>}
      </div>
      <Switch checked={checked} onChange={onChange} label={title} />
    </div>
  );
}

export function NumberField({ label, hint, code, value, onChange, min, max, whole = true }: {
  label: string;
  hint?: React.ReactNode;
  code?: string;
  value: number;
  onChange: (value: number) => void;
  min?: number;
  max?: number;
  whole?: boolean;
}) {
  // What is being typed, so an empty box doesn't jump to 0 halfway.
  const [text, setText] = useState<string | null>(null);
  return (
    <label className="block">
      <span className="label mb-1 block">{label}</span>
      <input
        type="number"
        className="input"
        min={min}
        max={max}
        step={whole ? 1 : 'any'}
        value={text ?? String(value)}
        onChange={e => {
          setText(e.target.value);
          const n = Number(e.target.value);
          if (e.target.value.trim() !== '' && Number.isFinite(n)) onChange(whole ? Math.trunc(n) : n);
        }}
        onBlur={() => setText(null)}
      />
      {hint && <span className="mt-1 block text-[13px] text-ink-400">{hint}</span>}
      {code && <Code>{code}</Code>}
    </label>
  );
}

export function JsonField({ label, code, value, onChange }: { label: string; code: string; value: string; onChange: (value: string) => void }) {
  let valid = true;
  try { JSON.parse(value); } catch { valid = false; }
  return (
    <label className="block">
      <span className="label mb-1 block">{label}</span>
      <textarea className="input min-h-28 font-mono text-xs" value={value} onChange={e => onChange(e.target.value)} spellCheck={false} aria-invalid={!valid} />
      {!valid && <span className="mt-1 block text-[13px] text-danger">This isn't valid JSON.</span>}
      <Code>{code}</Code>
    </label>
  );
}

export function Code({ children }: { children: React.ReactNode }) {
  return <span className="mt-0.5 block break-all font-mono text-xs text-ink-400">{children}</span>;
}
