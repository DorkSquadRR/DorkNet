import { useEffect, useMemo, useState } from 'react';
import { api, get } from '../lib/api';
import { useToast } from '../components/Toast';
import { Plus, RefreshCw, Trash } from '../components/Icons';

type ValueType = 'bool' | 'int' | 'float' | 'string' | 'list';
type Value = boolean | number | string | string[];

interface Override {
  test: string;
  parameter: string; // empty for a gate
  value: Value;
}

interface Parameter {
  name: string;
  type: ValueType;
  default: string | null;
  options: string[] | null;
  min: number | null;
  max: number | null;
}

interface Definition {
  name: string;
  area: string;
  title: string;
  isGate: boolean;
  parameters: Parameter[];
  note: string | null;
}

interface SplitTestSettings {
  overrides: Override[];
  catalog: Definition[];
  updatedAt: string;
}

const keyOf = (test: string, parameter: string) => `${test}/${parameter}`;
// An empty field is a test nobody set, so a list set to nothing is a comma.
const toText = (value: Value) => (Array.isArray(value) ? value.join('\n') || ',' : String(value));

// What is typed in a field, as the value the game reads. Throws a message for
// the toast when it can't be one.
function parse(label: string, type: ValueType, text: string): Value {
  const trimmed = text.trim();
  switch (type) {
    case 'bool':
      return trimmed === 'true';
    case 'int':
    case 'float': {
      const n = Number(trimmed);
      if (trimmed === '' || !Number.isFinite(n)) throw new Error(`${label} must be a number.`);
      if (type === 'int' && !Number.isInteger(n)) throw new Error(`${label} must be a whole number.`);
      return n;
    }
    case 'list':
      return trimmed.split(/[\n,]/).map((item) => item.trim()).filter(Boolean);
    default:
      return trimmed;
  }
}

// The A/B tests built into the 2023 client. An empty field means the game's
// own default, and is not sent.
export function SplitTests() {
  const toast = useToast();
  const [settings, setSettings] = useState<SplitTestSettings | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [fields, setFields] = useState<Record<string, string>>({});
  const [custom, setCustom] = useState<Override[]>([]);
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [filter, setFilter] = useState('');
  const [onlySet, setOnlySet] = useState(false);

  const show = (next: SplitTestSettings) => {
    const known = new Set(next.catalog.flatMap((t) => t.parameters.map((p) => keyOf(t.name, p.name))));
    const nextFields: Record<string, string> = {};
    const nextCustom: Override[] = [];
    for (const o of next.overrides) {
      const key = keyOf(o.test, o.parameter);
      if (known.has(key)) nextFields[key] = toText(o.value);
      else nextCustom.push(o);
    }
    setSettings(next);
    setFields(nextFields);
    setCustom(nextCustom);
    setDirty(false);
  };

  const load = async () => {
    setError(null);
    try {
      show(await get<SplitTestSettings>('/settings/split-tests'));
    } catch (e) {
      setError((e as Error).message);
    }
  };

  useEffect(() => { void load(); }, []);

  const areas = useMemo(() => {
    const needle = filter.trim().toLowerCase();
    const groups = new Map<string, Definition[]>();
    for (const test of settings?.catalog ?? []) {
      const text = [test.title, test.name, ...test.parameters.map((p) => p.name)].join(' ').toLowerCase();
      if (needle && !text.includes(needle)) continue;
      if (onlySet && !test.parameters.some((p) => fields[keyOf(test.name, p.name)])) continue;
      groups.set(test.area, [...(groups.get(test.area) ?? []), test]);
    }
    return [...groups];
  }, [settings, filter, onlySet, fields]);

  if (error) {
    return (
      <section id="split-tests" aria-label="A/B tests" className="card scroll-mt-[72px] px-4 py-3.5 sm:px-[18px]">
        <h2>A/B tests</h2>
        <p className="mt-2 text-xs text-danger">Couldn't load the tests: {error}</p>
        <button onClick={load} className="btn-secondary mt-3 text-xs">Try again</button>
      </section>
    );
  }
  if (!settings) return null;

  const setCount = Object.values(fields).filter(Boolean).length + custom.length;

  const setField = (key: string, value: string) => {
    setFields((prev) => ({ ...prev, [key]: value }));
    setDirty(true);
  };

  const clearAll = () => {
    setFields({});
    setCustom([]);
    setDirty(true);
  };

  const addCustom = (entry: Override) => {
    const taken = custom.some((o) => o.test === entry.test && o.parameter === entry.parameter)
      || settings.catalog.some((t) => t.name === entry.test && t.parameters.some((p) => p.name === entry.parameter));
    if (taken) {
      toast.push('That setting is already in the list.', 'error');
      return false;
    }
    setCustom((prev) => [...prev, entry]);
    setDirty(true);
    return true;
  };

  const save = async () => {
    setBusy(true);
    try {
      const overrides: Override[] = [...custom];
      for (const test of settings.catalog) {
        for (const p of test.parameters) {
          const text = fields[keyOf(test.name, p.name)];
          if (!text?.trim()) continue;
          overrides.push({
            test: test.name,
            parameter: p.name,
            value: parse(p.name || test.name, p.type, text),
          });
        }
      }
      show(await api<SplitTestSettings>('/settings/split-tests', { method: 'POST', body: { overrides } }));
      toast.push('Saved. Players get it the next time they start the game.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  return (
    <section id="split-tests" aria-label="A/B tests" className="card scroll-mt-[72px] px-4 py-3.5 sm:px-[18px]">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0 flex-1">
          <h2>A/B tests</h2>
          <p className="mt-1 text-xs text-ink-400">
            Unfinished and alternative features built into the 2023 game. Anything left on its default
            is up to the game. Works for PC players with the DorkNet mod, from the next time they start
            the game. Most of these were never finished by Rec Room, so try one at a time.
          </p>
          <p className="mt-2 text-[11px] text-ink-500">
            {setCount === 0 ? 'Everything is on its default.' : `${setCount} changed from the default.`}
            {dirty && ' Not saved yet.'}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <button onClick={clearAll} disabled={busy || setCount === 0} className="btn-secondary text-xs">
            <RefreshCw />
            Clear all
          </button>
          <button onClick={save} disabled={busy || !dirty} className="btn-primary text-xs">
            {busy ? 'Saving...' : 'Save'}
          </button>
        </div>
      </div>

      <div className="mt-5 flex flex-wrap items-center gap-4">
        <input
          className="input max-w-xs"
          type="search"
          placeholder="Search tests"
          aria-label="Search tests"
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
        />
        <label className="flex items-center gap-2 text-xs text-ink-200">
          <input
            type="checkbox"
            checked={onlySet}
            onChange={(e) => setOnlySet(e.target.checked)}
            className="size-4 rounded border-ink-700 bg-ink-950 text-brand-500 focus:ring-brand-500/30"
          />
          Only changed
        </label>
      </div>

      {areas.length === 0 && <p className="mt-5 text-xs text-ink-400">No tests match.</p>}

      {/* What is typed while saving would be overwritten by the answer. */}
      <fieldset disabled={busy} className="min-w-0">
      {areas.map(([area, tests]) => (
        <section key={area} className="mt-6">
          <h3 className="text-xs font-semibold uppercase tracking-wider text-ink-400">{area}</h3>
          <div className="mt-3 grid items-start gap-3 lg:grid-cols-2">
            {tests.map((test) => (
              <div key={test.name} className="rounded-lg border border-ink-800 bg-ink-950/30 p-4">
                <div className="text-sm font-medium text-ink-50">{test.title}</div>
                <div className="break-all font-mono text-[11px] text-ink-500">{test.name}</div>
                {test.note && <p className="mt-1 text-[11px] text-ink-400">{test.note}</p>}
                <div className="mt-3 space-y-3">
                  {test.parameters.map((p) => {
                    const key = keyOf(test.name, p.name);
                    return (
                      <Field key={key} parameter={p} value={fields[key] ?? ''} onChange={(v) => setField(key, v)} />
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        </section>
      ))}

      <section className="mt-6">
        <h3 className="text-xs font-semibold uppercase tracking-wider text-ink-400">Not in this list</h3>
        <p className="mt-1 text-[11px] text-ink-500">
          Set a test by its exact name. Leave the setting empty for a simple on/off gate.
        </p>
        {custom.map((o) => (
          <div
            key={keyOf(o.test, o.parameter)}
            className="mt-3 flex items-center justify-between gap-3 rounded-lg border border-ink-800 bg-ink-950/30 px-4 py-2"
          >
            <span className="min-w-0 break-all font-mono text-xs text-ink-100">
              {o.parameter ? `${o.test} / ${o.parameter}` : o.test} = {JSON.stringify(o.value)}
            </span>
            <button
              onClick={() => { setCustom((prev) => prev.filter((x) => x !== o)); setDirty(true); }}
              className="btn-ghost text-xs"
              aria-label={`Remove ${o.test} ${o.parameter}`}
            >
              <Trash />
            </button>
          </div>
        ))}
        <AddByName onAdd={addCustom} />
      </section>
      </fieldset>
    </section>
  );
}

function Field({
  parameter: p,
  value,
  onChange,
}: {
  parameter: Parameter;
  value: string;
  onChange: (value: string) => void;
}) {
  const label = p.name || 'Enabled';
  const fallback = p.type === 'bool'
    ? `Game default (${p.default === 'true' ? 'on' : 'off'})`
    : p.default ? `Game default (${p.default})` : 'Game default';

  if (p.type === 'bool' || (p.type === 'string' && p.options)) {
    const options = p.type === 'bool' ? [['true', 'On'], ['false', 'Off']] : p.options!.map((o) => [o, o]);
    return (
      <label className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
        <span className="min-w-0 break-all font-mono text-xs text-ink-100">{label}</span>
        <select
          className={`input !w-48 !py-1.5 text-xs ${value ? '!border-brand-400' : ''}`}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        >
          <option value="">{fallback}</option>
          {options.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
        </select>
      </label>
    );
  }

  if (p.type === 'list') {
    return (
      <label className="block">
        <span className="font-mono text-xs text-ink-100">{label}</span>
        <textarea
          className={`input mt-1 min-h-20 font-mono text-xs ${value ? '!border-brand-400' : ''}`}
          placeholder={`${fallback}. One per line, or a comma for none.`}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        />
        {p.options && (
          <span className="mt-1 block text-[11px] text-ink-500">Known names: {p.options.join(', ')}</span>
        )}
      </label>
    );
  }

  return (
    <label className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
      <span className="min-w-0 break-all font-mono text-xs text-ink-100">{label}</span>
      <input
        className={`input !w-48 !py-1.5 text-xs ${value ? '!border-brand-400' : ''}`}
        type={p.type === 'string' ? 'text' : 'number'}
        step={p.type === 'float' ? 'any' : 1}
        min={p.min ?? undefined}
        max={p.max ?? undefined}
        placeholder={fallback}
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  );
}

function AddByName({ onAdd }: { onAdd: (entry: Override) => boolean }) {
  const toast = useToast();
  const [test, setTest] = useState('');
  const [parameter, setParameter] = useState('');
  const [type, setType] = useState<ValueType>('bool');
  const [text, setText] = useState('true');

  const changeType = (next: ValueType) => {
    setType(next);
    setText(next === 'bool' ? 'true' : '');
  };

  const add = () => {
    try {
      if (!test.trim()) throw new Error('Enter the name of the test.');
      if (!parameter.trim() && type !== 'bool') throw new Error('A gate is on or off. Enter a setting for other values.');
      const value = parse(parameter.trim() || test.trim(), type, text);
      if (!onAdd({ test: test.trim(), parameter: parameter.trim(), value })) return;
      setTest('');
      setParameter('');
      changeType('bool');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    }
  };

  return (
    <div className="mt-3 grid items-end gap-3 sm:grid-cols-2 lg:grid-cols-[2fr_2fr_1fr_1.5fr_auto]">
      <label className="block">
        <span className="label">Test</span>
        <input className="input mt-1 font-mono text-xs" value={test} onChange={(e) => setTest(e.target.value)} />
      </label>
      <label className="block">
        <span className="label">Setting</span>
        <input className="input mt-1 font-mono text-xs" value={parameter} onChange={(e) => setParameter(e.target.value)} />
      </label>
      <label className="block">
        <span className="label">Type</span>
        <select className="input mt-1 text-xs" value={type} onChange={(e) => changeType(e.target.value as ValueType)}>
          <option value="bool">On/off</option>
          <option value="int">Whole number</option>
          <option value="float">Number</option>
          <option value="string">Text</option>
          <option value="list">List</option>
        </select>
      </label>
      <label className="block">
        <span className="label">Value</span>
        {type === 'bool' ? (
          <select className="input mt-1 text-xs" value={text} onChange={(e) => setText(e.target.value)}>
            <option value="true">On</option>
            <option value="false">Off</option>
          </select>
        ) : (
          <input
            className="input mt-1 text-xs"
            placeholder={type === 'list' ? 'Separate with commas' : undefined}
            value={text}
            onChange={(e) => setText(e.target.value)}
          />
        )}
      </label>
      <button onClick={add} className="btn-secondary text-xs">
        <Plus />
        Add
      </button>
    </div>
  );
}
