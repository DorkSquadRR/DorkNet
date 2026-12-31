import { useEffect, useId, useRef, useState } from 'react';
import { Link } from 'react-router';
import { ApiError, downloadFile, dropUpload, post, uploadZip, type UploadProgress } from '../lib/api';
import { fileSize, relativeTime } from '../lib/format';
import { plural } from '../lib/ops';
import type { ArchiveStatus, Job } from '../lib/roomArchive';
import { useLive } from '../lib/useLive';
import { JobPanel, Progress } from '../components/import/JobPanel';
import { RoomList } from '../components/import/RoomList';
import { RefreshCw, Upload } from '../components/Icons';
import { PageHeader } from '../components/PageHeader';
import { LoadError, Loading, Panel } from '../components/Panel';
import { Status } from '../components/Status';
import { TabPanel, Tabs, useTabParam } from '../components/Tabs';
import { useToast } from '../components/Toast';

type Tab = 'archive' | 'zip';
const TABS: Array<{ key: Tab; label: string }> = [{ key: 'archive', label: 'From the archive' }, { key: 'zip', label: 'From a zip' }];
const HIDDEN = 'dn-import-job-hidden';

export function ImportRoom() {
  const id = useId();
  const [tab, setTab] = useTabParam<Tab>('archive', ['archive', 'zip']);
  const status = useLive<ArchiveStatus>('/room-archive', 60_000);
  const [fast, setFast] = useState(false);
  const jobs = useLive<{ job: Job | null }>('/room-archive/job', fast ? 1_500 : 20_000);
  const job = jobs.data?.job ?? null;
  const running = job?.state === 'running';
  useEffect(() => setFast(running), [running]);
  // The lists are read again whenever a job ends.
  const version = job && !running ? job.id : '';
  const refreshStatus = status.refresh;
  useEffect(() => { if (version) void refreshStatus(); }, [version, refreshStatus]);
  const [hidden, setHidden] = useState(() => sessionStorage.getItem(HIDDEN));
  const started = () => { void jobs.refresh(); window.scrollTo({ top: 0, behavior: 'smooth' }); };

  return (
    <div>
      <PageHeader title="Import rooms" blurb="Rooms saved by a later game are converted for this one first, if a converter is set up." />
      {jobs.error && <LoadError what="what is running" error={jobs.error} onRetry={jobs.refresh} className="mb-3.5" />}
      {job && (running || hidden !== job.id) && (
        <JobPanel key={job.id} job={job} onChanged={() => void jobs.refresh()} onHide={() => { sessionStorage.setItem(HIDDEN, job.id); setHidden(job.id); }} />
      )}
      <Tabs tabs={TABS} active={tab} onChange={setTab} idBase={id} label="Where the rooms come from" />
      <TabPanel idBase={id} active={tab}>
        {status.error && <LoadError what="the archive" error={status.error} onRetry={status.refresh} className="mb-3.5" />}
        {tab === 'archive' && !status.data && !status.error && <Loading what="the archive" />}
        {tab === 'archive' && status.data && <Archive status={status.data} running={running} version={version} onStarted={started} />}
        {/* Kept while the other tab is open: an upload can take a while. */}
        <div hidden={tab !== 'zip'}>
          <Zip job={job} converter={status.data?.converter ?? 'none'} visible={tab === 'zip'} version={version} onStarted={started} />
        </div>
      </TabPanel>
    </div>
  );
}

function Archive({ status, running, version, onStarted }: { status: ArchiveStatus; running: boolean; version: string; onStarted: () => void }) {
  const toast = useToast();
  if (!status.configured) return <HowToConnect />;

  const scan = async () => {
    try { await post('/room-archive/scan'); onStarted(); }
    catch (e) { toast.push(`The archive wasn't read: ${(e as Error).message}`, 'error'); }
  };
  const download = async () => {
    try { await downloadFile('/room-archive/rooms.json', 'rooms.json'); }
    catch (e) { toast.push(`The list wasn't downloaded: ${(e as Error).message}`, 'error'); }
  };

  return (
    <>
      <Panel className="mb-3.5">
        <div className="flex flex-wrap items-center gap-x-5 gap-y-3">
          <dl className="flex w-full min-w-0 flex-wrap sm:w-auto sm:flex-1 gap-x-7 gap-y-2 text-[13.5px]">
            <Fact label="Archive">
              {status.problem ? <Status kind="bad">{status.problem}</Status> : <span className="break-all">{status.place}</span>}
            </Fact>
            <Fact label="List">{status.scannedAt ? `${plural(status.rooms, 'room')}, made ${relativeTime(status.scannedAt)}` : 'Not made yet'}</Fact>
            <Fact label="Converter">
              {status.converter === 'ready' ? <Status kind="ok">Working</Status>
                : status.converter === 'none' ? <Status kind="off">Not set up</Status> : <Status kind="bad">Not answering</Status>}
            </Fact>
          </dl>
          <div className="flex flex-wrap gap-2">
            {status.scannedAt && <button type="button" className="btn-secondary" onClick={download}>Download the list</button>}
            <button type="button" className={status.scannedAt ? 'btn-secondary' : 'btn-primary'} onClick={scan} disabled={running || !!status.problem}>
              <RefreshCw /> {status.scannedAt ? 'Update the list' : 'Make the list'}
            </button>
          </div>
        </div>
      </Panel>
      {status.scannedAt
        ? <RoomList source={null} converter={status.converter} busy={running} version={version} onStarted={onStarted} />
        : <p className="px-1 text-[13.5px] text-ink-400">The server reads every room folder once and writes down what is in it. The first time can take a while; after that only new and changed rooms are read.</p>}
    </>
  );
}

const Fact = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <div className="min-w-0"><dt className="text-[13px] text-ink-400">{label}</dt><dd>{children}</dd></div>
);

function HowToConnect() {
  return (
    <Panel title="No archive is connected">
      <div className="max-w-[72ch] space-y-3 text-[13.5px] text-ink-200">
        <p>The server can read rooms straight from a folder on an SFTP server. It only ever lists and reads there. Set these for the server and restart it:</p>
        <pre className="overflow-x-auto rounded-md bg-ink-850 p-3 text-[12.5px]">{`RoomArchive__Host=files.example.com
RoomArchive__Port=22
RoomArchive__Username=rooms
RoomArchive__Root=folder/with/the/rooms
RoomArchive__HostKey=SHA256:…
RoomArchive__ConverterUrl=http://room-converter:8090`}</pre>
        <p>The login goes in a Docker secret, not in a setting: <code>room_archive_password</code> or <code>room_archive_key</code>, which the server reads from <code>/run/secrets/</code>. Give it an account that can only read that folder.</p>
        <p>If you leave the host key out, the server tells you which key it saw. The guide is <code>docs/room-archive.md</code>.</p>
      </div>
    </Panel>
  );
}

function Zip({ job, converter, visible, version, onStarted }: {
  job: Job | null; converter: ArchiveStatus['converter']; visible: boolean; version: string; onStarted: () => void;
}) {
  const input = useRef<HTMLInputElement>(null);
  const stop = useRef<AbortController | null>(null);
  const [file, setFile] = useState<File | null>(null);
  const [progress, setProgress] = useState<UploadProgress | null>(null);
  const [upload, setUpload] = useState<string | null>(null);
  const [read, setRead] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const running = job?.state === 'running';

  const current = useRef<string | null>(null);
  useEffect(() => { current.current = upload; }, [upload]);
  // Leaving the page ends a transfer that nobody would pick up again.
  useEffect(() => () => stop.current?.abort(), []);

  // The upload is read as soon as it is there; if something else is running,
  // when that is done. Asked again when another job is shown by then: ours may
  // have ended unseen, and the server says so.
  const jobId = job?.id ?? '';
  const ours = !!upload && job?.kind === 'read' && job.uploadId === upload;
  const asked = useRef<string | null>(null);
  useEffect(() => {
    const ask = `${upload} ${jobId}`;
    if (!upload || read || running || error || ours || asked.current === ask) return;
    asked.current = ask;
    post<{ ready?: boolean }>(`/room-archive/uploads/${upload}/read`).then(r => {
      if (current.current !== upload) return;
      if (r?.ready) setRead(true); else onStarted();
    }).catch(e => {
      if (current.current !== upload) return;
      // Something else was faster: wait for it.
      if (e instanceof ApiError && e.status === 409) { asked.current = null; onStarted(); }
      else setError((e as Error).message);
    });
  }, [upload, read, running, error, ours, jobId, onStarted]);
  const failed = useRef<string | null>(null);
  useEffect(() => {
    if (!ours || running || !job || failed.current === job.id) return;
    if (job.state === 'done') setRead(true);
    else { failed.current = job.id; setError(job.error ?? 'Reading the zip was stopped.'); }
  }, [job, ours, running]);
  const again = () => {
    if (!upload) return;
    setError(null);
    post<{ ready?: boolean }>(`/room-archive/uploads/${upload}/read`).then(r => {
      if (current.current !== upload) return;
      if (r?.ready) setRead(true); else onStarted();
    }).catch(e => { if (current.current === upload) setError((e as Error).message); });
  };

  const locked = running && !!upload && job.uploadId === upload;
  const clear = () => {
    stop.current?.abort();
    if (upload) dropUpload(upload);
    setFile(null); setProgress(null); setUpload(null); setRead(false); setError(null);
  };
  const choose = async (f: File) => {
    clear();
    setFile(f);
    const mine = stop.current = new AbortController();
    try {
      const id = await uploadZip(f, setProgress, mine.signal);
      if (mine.signal.aborted) dropUpload(id); else setUpload(id);
    } catch (e) {
      if (!mine.signal.aborted) setError((e as Error).message);
    }
  };

  return (
    <>
      <Panel className="mb-3.5">
        <input ref={input} type="file" accept=".zip" className="sr-only" tabIndex={-1} aria-hidden
          onChange={e => { const f = e.target.files?.[0]; e.target.value = ''; if (f) void choose(f); }} />
        <div className="flex flex-wrap items-center gap-3"
          onDragOver={e => e.preventDefault()}
          onDrop={e => { e.preventDefault(); const f = e.dataTransfer.files[0]; if (f && !locked) void choose(f); }}>
          <div className="min-w-0 flex-1 text-[13.5px]">
            {file
              ? <><b className="break-all">{file.name}</b> <span className="text-ink-400">{fileSize(file.size)}</span></>
              : 'Choose or drop a zip with one or more rooms: a room export or a Studio room folder.'}
          </div>
          <button type="button" className={file ? 'btn-secondary' : 'btn-primary'} onClick={() => input.current?.click()} disabled={locked}><Upload /> {file ? 'Another zip' : 'Choose a zip'}</button>
          {file && <button type="button" className="btn-secondary" onClick={clear} disabled={locked}>{upload || error ? 'Remove' : 'Stop'}</button>}
        </div>
        {file && !read && !error && (
          <div className="mt-3">
            <Progress done={upload ? 0 : progress?.loaded ?? 0} total={upload ? 0 : file.size} />
            <p className="mt-1.5 text-[13px] text-ink-400" aria-live="polite">{upload ? (running && !ours ? 'Uploaded. The server reads it when the running job is done.' : 'Uploaded. The server is reading it…') : `Uploading, ${progress?.percent ?? 0}%`}</p>
          </div>
        )}
        {error && (
          <div className="mt-2 flex flex-wrap items-center gap-3">
            <p role="alert" className="text-[13.5px] text-danger">{error}</p>
            {upload && !read && <button type="button" className="btn-secondary" onClick={again} disabled={running}>Try again</button>}
          </div>
        )}
        {!file && <p className="mt-2 text-[13px] text-ink-400">Only loose files and no zip? Use the <Link to="/import-room-legacy" className="underline">old way</Link>.</p>}
      </Panel>
      {visible && upload && read && <RoomList key={upload} source={upload} converter={converter} busy={running} version={version} onStarted={onStarted} />}
    </>
  );
}
