import { useEffect, useId, useMemo, useRef, useState } from 'react';
import { clock, shortDate } from '../lib/format';

export interface Series {
  label: string;
  // null where nothing was recorded: the line breaks there.
  values: Array<number | null>;
  colour: 'main' | 'before';
  // Shade the area under the line (the series the chart is about).
  area?: boolean;
}

const COLOUR = { main: 'rgb(var(--chart))', before: 'rgb(var(--chart-before))' };
const MINUTE = 60_000;

// A round step that gives three to five grid lines.
function niceStep(max: number, whole: boolean): number {
  const rough = max / 4;
  const power = 10 ** Math.floor(Math.log10(rough));
  const step = [1, 2, 2.5, 5, 10].map(m => m * power).find(s => s >= rough) ?? 10 * power;
  return whole ? Math.max(1, Math.ceil(step)) : step;
}

// Local, round times along the axis: every 15 minutes in an hour, every day
// in a week.
function ticks(from: number, to: number): Array<{ at: number; label: string }> {
  const span = to - from;
  const out: Array<{ at: number; label: string }> = [];
  const t = new Date(from);
  if (span > 26 * 60 * MINUTE) {
    const days = span / (24 * 60 * MINUTE);
    const every = days > 10 ? 5 : 1;
    t.setHours(0, 0, 0, 0);
    for (let i = 0; t.getTime() <= to; t.setDate(t.getDate() + 1), i++) {
      if (t.getTime() < from || (every > 1 && i % every !== 1)) continue;
      out.push({
        at: t.getTime(),
        label: every > 1 ? t.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) : t.toLocaleDateString(undefined, { weekday: 'short' }),
      });
    }
    return out;
  }
  const minutes = span <= 70 * MINUTE ? 15 : span <= 9 * 60 * MINUTE ? 120 : 240;
  if (minutes < 60) t.setMinutes(Math.floor(t.getMinutes() / minutes) * minutes, 0, 0);
  else t.setHours(Math.floor(t.getHours() / (minutes / 60)) * (minutes / 60), 0, 0, 0);
  for (; t.getTime() <= to; t.setMinutes(t.getMinutes() + minutes)) {
    if (t.getTime() < from) continue;
    out.push({ at: t.getTime(), label: t.toLocaleTimeString(undefined, { hour: 'numeric', minute: minutes < 60 ? '2-digit' : undefined }) });
  }
  return out;
}

// Line chart over time with one y axis. Point at it (or focus it and use the
// arrow keys) for exact values; screen readers get the same as a table.
export function Chart({ label, from, to, stepMinutes, series, format = String, unit = '', height = 280, limit, mark, floor = 4, whole = true, empty }: {
  label: string;
  from: string;
  to: string;
  stepMinutes: number;
  series: Series[];
  format?: (v: number) => string;
  // Short unit after the axis numbers, such as " ms".
  unit?: string;
  height?: number;
  // A level worth knowing about, drawn as a dashed line.
  limit?: { value: number; label: string };
  // A moment worth knowing about, drawn as a vertical line.
  mark?: { at: string; label: string } | null;
  // The axis never tops out below this, so one failure isn't a mountain.
  floor?: number;
  whole?: boolean;
  empty: string;
}) {
  const wrap = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(0);
  const [active, setActive] = useState<number | null>(null);
  const tipId = useId();
  useEffect(() => {
    const el = wrap.current;
    if (!el) return;
    const ro = new ResizeObserver(([entry]) => setWidth(Math.floor(entry.contentRect.width)));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  const start = new Date(from).getTime();
  const end = new Date(to).getTime();
  const count = series[0]?.values.length ?? 0;
  const timeAt = (i: number) => Math.min(end, start + i * stepMinutes * MINUTE);
  const known = series.flatMap(s => s.values).filter((v): v is number => v !== null);
  const seen = Math.max(0, ...known);
  // Show the limit only once the values come near it; far below, it would
  // squash the line flat.
  const showLimit = limit && seen >= limit.value * 0.5;
  const step = niceStep(Math.max(floor, seen * 1.08, showLimit ? limit.value * 1.1 : 0), whole);
  const max = Math.max(step, Math.ceil(Math.max(floor, seen * 1.02, showLimit ? limit.value * 1.05 : 0) / step) * step);

  const axis = format(max) + unit;
  const L = Math.max(28, axis.length * 7.2 + 12);
  const last = series.map(s => s.values[s.values.length - 1] ?? null);
  const R = Math.max(18, ...last.map(v => (v === null ? 0 : (format(v) + unit).length * 7.6 + 18)));
  const T = 12, B = 26;
  const X = (i: number) => (count < 2 ? L : L + (i * (width - L - R)) / (count - 1));
  const atTime = (t: number) => L + ((t - start) / Math.max(1, end - start)) * (width - L - R);
  const Y = (v: number) => T + (height - T - B) * (1 - v / max);

  const drawn = useMemo(() => {
    if (width === 0) return [];
    return series.map(s => {
      let line = '';
      let area = '';
      let run: number[] = [];
      const dots: number[] = [];
      const flush = () => {
        if (run.length > 1) {
          line += run.map((i, n) => `${n ? 'L' : 'M'}${X(i).toFixed(1)} ${Y(s.values[i]!).toFixed(1)}`).join('');
          area += `M${X(run[0]).toFixed(1)} ${Y(0)}${run.map(i => `L${X(i).toFixed(1)} ${Y(s.values[i]!).toFixed(1)}`).join('')}V${Y(0)}Z`;
        } else if (run.length === 1) dots.push(run[0]);
        run = [];
      };
      s.values.forEach((v, i) => { if (v === null) flush(); else run.push(i); });
      flush();
      return { line, area, dots };
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [series, width, height, max, L, R, count]);

  const pick = (clientX: number, el: Element) => {
    const x = clientX - el.getBoundingClientRect().left;
    const i = Math.round(((x - L) / Math.max(1, width - L - R)) * (count - 1));
    setActive(Math.min(count - 1, Math.max(0, i)));
  };
  const onKeyDown = (e: React.KeyboardEvent) => {
    const move = { ArrowLeft: -1, ArrowRight: 1, PageUp: -6, PageDown: 6 }[e.key];
    if (move !== undefined) setActive(a => Math.min(count - 1, Math.max(0, (a ?? count - 1) + move)));
    else if (e.key === 'Home') setActive(0);
    else if (e.key === 'End') setActive(count - 1);
    else if (e.key === 'Escape' && active !== null) { setActive(null); e.stopPropagation(); }
    else return;
    e.preventDefault();
  };

  const long = end - start > 26 * 60 * MINUTE;
  const when = (i: number) => {
    const d = new Date(timeAt(i));
    const isNow = i === count - 1;
    return isNow ? 'Now' : long ? `${d.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' })}, ${clock(d)}` : clock(d);
  };
  const say = (v: number | null) => (v === null ? 'not recorded' : format(v) + unit);
  // End labels that would touch: push the lower one down.
  const ends = series
    .map((s, n) => ({ n, v: last[n], s }))
    .filter((e): e is { n: number; v: number; s: Series } => e.v !== null)
    .sort((a, b) => b.v - a.v)
    .reduce<Array<{ n: number; v: number; s: Series; y: number }>>((out, e) => {
      const y = Math.max(Y(e.v), out.length ? out[out.length - 1].y + 16 : 0);
      return [...out, { ...e, y }];
    }, []);
  const axisTicks = width ? ticks(start, end).filter(t => atTime(t.at) < width - R - 38 && atTime(t.at) > L - 4) : [];
  const spacing = axisTicks.length > 1 ? atTime(axisTicks[1].at) - atTime(axisTicks[0].at) : 999;
  const everyNth = Math.max(1, Math.ceil(56 / spacing));
  const markX = mark && new Date(mark.at).getTime() > start ? atTime(new Date(mark.at).getTime()) : null;

  return (
    <div ref={wrap} className="relative" style={{ height }}>
      {width > 0 && known.length === 0 && (
        <div className="flex h-full items-center justify-center px-6 text-center text-[13px] text-ink-400">{empty}</div>
      )}
      {width > 0 && known.length > 0 && (
        <>
          <svg
            width={width}
            height={height}
            className="block touch-pan-y rounded-md text-[12.5px]"
            role="img"
            aria-label={`${label}. Use the left and right arrow keys to read values.`}
            aria-describedby={active === null ? undefined : tipId}
            tabIndex={0}
            onKeyDown={onKeyDown}
            onBlur={() => setActive(null)}
            onPointerMove={e => pick(e.clientX, e.currentTarget)}
            onPointerDown={e => pick(e.clientX, e.currentTarget)}
            onPointerLeave={() => setActive(null)}
          >
            {Array.from({ length: Math.round(max / step) + 1 }, (_, i) => i * step).map(v => (
              <g key={v}>
                <path d={`M${L} ${Y(v)}H${width - R}`} stroke={v ? 'rgb(var(--ink-800))' : 'rgb(var(--ink-700))'} />
                <text x={L - 8} y={Y(v) + 4} textAnchor="end" fill="rgb(var(--ink-400))">{format(v)}{unit}</text>
              </g>
            ))}
            {axisTicks.map((t, i) => i % everyNth === 0 && (
              <text key={t.at} x={atTime(t.at)} y={height - 5} textAnchor={atTime(t.at) < L + 14 ? 'start' : 'middle'} fill="rgb(var(--ink-400))">{t.label}</text>
            ))}
            <text x={width - R} y={height - 5} textAnchor="end" fill="rgb(var(--ink-400))">Now</text>

            {showLimit && (
              <>
                <path d={`M${L} ${Y(limit.value)}H${width - R}`} stroke="rgb(var(--ink-500))" strokeWidth={1.5} strokeDasharray="6 4" />
                <text x={L + 6} y={Y(limit.value) - 6} fill="rgb(var(--ink-400))">{limit.label}</text>
              </>
            )}
            {series.map((s, n) => (
              <g key={s.label}>
                {s.area && <path d={drawn[n]?.area} fill={COLOUR[s.colour]} opacity={0.1} />}
                <path d={drawn[n]?.line} fill="none" stroke={COLOUR[s.colour]} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
                {drawn[n]?.dots.map(i => <circle key={i} cx={X(i)} cy={Y(s.values[i]!)} r={2.5} fill={COLOUR[s.colour]} />)}
              </g>
            ))}
            {markX !== null && (
              <>
                <path d={`M${markX} ${T}V${height - B}`} stroke="rgb(var(--ink-600))" />
                <text x={markX > width / 2 ? markX - 6 : markX + 6} y={T + 9} textAnchor={markX > width / 2 ? 'end' : 'start'} fill="rgb(var(--ink-400))">{mark!.label}</text>
              </>
            )}
            {ends.map(e => (
              <g key={e.s.label}>
                <circle cx={X(count - 1)} cy={Y(e.v)} r={5} fill={COLOUR[e.s.colour]} stroke="rgb(var(--ink-950))" strokeWidth={2} />
                <text x={X(count - 1) + 9} y={e.y + 4} fill="rgb(var(--ink-50))" fontWeight={700}>{format(e.v)}{unit}</text>
              </g>
            ))}
            {active !== null && (
              <>
                <path d={`M${X(active)} ${T}V${height - B}`} stroke="rgb(var(--ink-500))" />
                {series.map(s => s.values[active] !== null && (
                  <circle key={s.label} cx={X(active)} cy={Y(s.values[active]!)} r={5} fill={COLOUR[s.colour]} stroke="rgb(var(--ink-950))" strokeWidth={2} />
                ))}
              </>
            )}
          </svg>
          {active !== null && (
            <div
              id={tipId}
              role="status"
              className="pointer-events-none absolute top-1 z-10 whitespace-nowrap rounded-md border border-ink-700 bg-ink-950 px-3 py-2 text-[13px] shadow-float"
              style={X(active) > width / 2 ? { right: width - X(active) + 12 } : { left: X(active) + 12 }}
            >
              <div className="mb-0.5 text-ink-400">{when(active)}</div>
              {series.map(s => (
                <div key={s.label} className="flex items-center gap-2">
                  <i className="h-0.5 w-3.5" style={{ background: COLOUR[s.colour] }} />
                  <b>{say(s.values[active])}</b>
                  {series.length > 1 && <span className="text-ink-400">{s.label}</span>}
                </div>
              ))}
            </div>
          )}
          <table className="sr-only">
            <caption>{label}</caption>
            <thead><tr><th>Time</th>{series.map(s => <th key={s.label}>{s.label}</th>)}</tr></thead>
            <tbody>
              {Array.from({ length: count }, (_, i) => (
                <tr key={i}><td>{long ? `${shortDate(new Date(timeAt(i)).toISOString())} ` : ''}{clock(new Date(timeAt(i)))}</td>{series.map(s => <td key={s.label}>{say(s.values[i])}</td>)}</tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </div>
  );
}

// Names the lines above the chart.
export function Legend({ series }: { series: Series[] }) {
  return (
    <span className="flex flex-wrap gap-x-3.5 gap-y-1">
      {series.map(s => (
        <span key={s.label} className="inline-flex items-center gap-1.5">
          <i className="h-0.5 w-3.5" style={{ background: COLOUR[s.colour] }} />{s.label}
        </span>
      ))}
    </span>
  );
}
