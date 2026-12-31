import { useState } from 'react';
import { Link } from 'react-router';
import { del } from '../../lib/api';
import { relativeTime } from '../../lib/format';
import { plural } from '../../lib/ops';
import type { Job } from '../../lib/roomArchive';
import { Panel } from '../Panel';
import { Status, type StatusKind } from '../Status';
import { useToast } from '../Toast';

const TITLES: Record<Job['kind'], Record<Job['state'], string>> = {
  scan: { running: 'Reading the archive', done: 'The list is up to date', failed: 'The archive wasn\'t read', stopped: 'Reading the archive was stopped' },
  read: { running: 'Reading the zip', done: 'The zip was read', failed: 'The zip wasn\'t read', stopped: 'Reading the zip was stopped' },
  import: { running: 'Importing', done: 'Import finished', failed: 'The import stopped with an error', stopped: 'The import was stopped' },
};
const ITEM: Record<Job['items'][number]['state'], { kind: StatusKind; word: string }> = {
  waiting: { kind: 'off', word: 'Waiting' }, working: { kind: 'warn', word: 'Working' }, done: { kind: 'ok', word: 'Imported' }, failed: { kind: 'bad', word: 'Not imported' },
};

// Worth looking at first; the server's order within each.
const FIRST: Array<Job['items'][number]['state']> = ['working', 'failed', 'done', 'waiting'];
const ROWS = 100;

// What is running on the server, or how the last run ended.
export function JobPanel({ job, onHide, onChanged }: { job: Job; onHide: () => void; onChanged: () => void }) {
  const toast = useToast();
  const [stopping, setStopping] = useState(false);
  const [rows, setRows] = useState(ROWS);
  const running = job.state === 'running';
  // An import can have thousands of rooms, and this is drawn again every few seconds.
  const items = job.items.length > ROWS ? FIRST.flatMap(state => job.items.filter(i => i.state === state)) : job.items;
  const failed = job.items.filter(i => i.state === 'failed').length;
  const imported = job.items.filter(i => i.state === 'done').length;

  const stop = async () => {
    setStopping(true);
    try { await del('/room-archive/job'); }
    catch (e) { toast.push(`It wasn't stopped: ${(e as Error).message}`, 'error'); setStopping(false); }
    onChanged();
  };

  return (
    <Panel
      flush={job.items.length > 0}
      className="mb-3.5"
      title={TITLES[job.kind][job.state]}
      aside={running
        ? <button type="button" className="btn-secondary btn-sm" onClick={stop} disabled={stopping}>{stopping ? 'Stopping…' : 'Stop'}</button>
        : <span className="flex items-center gap-3">{relativeTime(job.finishedAt)}<button type="button" className="btn-secondary btn-sm" onClick={onHide}>Hide</button></span>}
    >
      <div className={job.items.length > 0 ? 'px-4 pb-3 sm:px-[18px]' : ''} aria-live="polite">
        {running && <Progress done={job.done} total={job.total} />}
        <p className="mt-2 text-[13px] text-ink-400">
          {running
            ? job.kind === 'import' ? `${job.done} of ${job.total} done${job.now ? `, now ${job.now}` : ''}`
              : `${plural(job.done, 'room')} so far${job.now ? `, now ${job.now}` : ''}`
            : job.error ?? (job.kind === 'import' ? [imported && `${imported} imported`, failed && `${failed} not imported`].filter(Boolean).join(', ') : plural(job.done, 'room'))}
        </p>
      </div>
      {job.items.length > 0 && (
        <div className="table-scroll max-h-[420px] overflow-y-auto">
          <table className="data min-w-[560px]">
            <thead><tr><th>Room</th><th>Result</th><th>What happened</th></tr></thead>
            <tbody>
              {items.slice(0, rows).map(i => (
                <tr key={i.id}>
                  <td className="align-top">{i.roomId ? <Link to={`/rooms/${i.roomId}`} className="font-bold hover:underline">{i.name}</Link> : i.name}</td>
                  <td className="whitespace-nowrap align-top"><Status kind={ITEM[i.state].kind}>{ITEM[i.state].word}</Status></td>
                  <td className="align-top text-[13px]">
                    {i.note && <div>{i.note}{i.state === 'working' && '…'}</div>}
                    {i.report.join('').length > 160
                      ? <details><summary className="cursor-pointer text-ink-400">What was changed and left out</summary><Lines lines={i.report} /></details>
                      : <Lines lines={i.report} />}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          {items.length > rows && (
            <button type="button" className="btn-ghost btn-sm m-2" onClick={() => setRows(rows + ROWS)}>Show more ({(items.length - rows).toLocaleString()} left)</button>
          )}
        </div>
      )}
    </Panel>
  );
}

function Lines({ lines }: { lines: string[] }) {
  return lines.length === 0 ? null : <ul className="space-y-0.5 text-ink-400">{lines.map((l, n) => <li key={n}>{l}</li>)}</ul>;
}

/** A bar without a total just moves: how much there is isn't known yet. */
export function Progress({ done, total }: { done: number; total: number }) {
  const known = total > 0 && done <= total;
  return (
    <div role="progressbar" aria-valuemin={0} aria-valuemax={known ? total : undefined} aria-valuenow={known ? done : undefined}
      className="h-1.5 w-full overflow-hidden rounded-full bg-ink-800">
      <div className={`h-full rounded-full bg-brand-500 transition-[width] duration-300 ${known ? '' : 'w-1/3 animate-pulse'}`}
        style={known ? { width: `${(done / total) * 100}%` } : undefined} />
    </div>
  );
}
