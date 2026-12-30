import { useEffect, useRef, useState } from 'react';
import { api, get } from '../lib/api';
import { nameOf } from '../lib/ops';
import { assetCdnUrl, imageCdnUrl, type CommunityBoardState, type PlayerDetail, type Room } from '../lib/types';
import { useLive } from '../lib/useLive';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError, Panel } from '../components/Panel';
import { PlayerCell } from '../components/PlayerAvatar';
import { PlayerPicker } from '../components/PlayerPicker';
import { useToast } from '../components/Toast';
import { Plus, Trash } from '../components/Icons';

export function CommunityBoard() {
  const { data: roomList } = useLive<Room[]>('/rooms');
  const [state, setState] = useState<CommunityBoardState | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const toast = useToast();

  const [saved, setSaved] = useState('');
  const load = () => {
    get<CommunityBoardState>('/communityboard').then(s => { setState(s); setSaved(JSON.stringify(s)); setErr(null); }).catch(e => setErr((e as Error).message));
  };
  useEffect(load, []);
  const header = (actions?: React.ReactNode) => <PageHeader title="Community board" blurb="The board in every player's dorm. Changes show the next time they load it." actions={actions} />;

  if (!state) return <div>{header()}{err ? <LoadError what="the board" error={err} onRetry={load} /> : <Loading what="the board" />}</div>;
  const changed = JSON.stringify(state) !== saved;

  const save = async () => {
    setBusy(true);
    try {
      // Server-side `CommunityBoardService.UpdateAsync` replaces every
      // field — null nested objects clear that section. We send the
      // whole state on every save, no PATCH semantics.
      const now = await api<CommunityBoardState>('/communityboard', { method: 'POST', body: state });
      // Keep what was typed while it was saving.
      setState(current => (current === state ? now : current));
      setSaved(JSON.stringify(now));
      toast.push('The board is saved.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div>
      {header(<>
        {changed && <span className="text-[13px] text-ink-400">Not saved yet</span>}
        <button type="button" onClick={save} disabled={busy || !changed} className="btn-primary">{busy ? 'Saving…' : 'Save the board'}</button>
      </>)}
      <div className="grid items-start gap-3.5 lg:grid-cols-2">
        <Announcement state={state} setState={setState} />
        <FeaturedPlayer state={state} setState={setState} />
        <FeaturedRoomGroup state={state} setState={setState} rooms={roomList ?? []} />
        <InstagramImages state={state} setState={setState} />
        <Videos state={state} setState={setState} />
      </div>
    </div>
  );
}

// ── Section panels ───────────────────────────────────────────────────

interface SectionProps {
  state: CommunityBoardState;
  setState: (s: CommunityBoardState) => void;
}

function Announcement({ state, setState }: SectionProps) {
  const a = state.currentAnnouncement;
  return (
    <Section title="Announcement" blurb="At the top of the board.">
      <label className="flex items-center gap-2 mb-3">
        <input
          type="checkbox"
          checked={!!a}
          onChange={e => setState({ ...state, currentAnnouncement: e.target.checked ? { message: '', moreInfoUrl: '' } : null })}
        />
        Show announcement
      </label>
      {a && (
        <div className="space-y-2">
          <Field label="Message">
            <textarea
              value={a.message}
              onChange={e => setState({ ...state, currentAnnouncement: { ...a, message: e.target.value } })}
              rows={2}
              className="input"
            />
          </Field>
          <Field label="Link for more (optional)">
            <input
              value={a.moreInfoUrl}
              onChange={e => setState({ ...state, currentAnnouncement: { ...a, moreInfoUrl: e.target.value } })}
              className="input"
              placeholder="https://…"
            />
          </Field>
          <PictureRow
            img={{ imageName: a.imageName ?? '', imageUrl: '' }}
            noLink
            onChange={next => setState({ ...state, currentAnnouncement: { ...a, imageName: next.imageName } })}
            onRemove={() => setState({ ...state, currentAnnouncement: { ...a, imageName: '' } })}
          />
          <p className="text-xs text-ink-400">The picture shows in the watch&apos;s news, not on the board.</p>
        </div>
      )}
    </Section>
  );
}

function FeaturedPlayer({ state, setState }: SectionProps) {
  const fp = state.featuredPlayer;
  const { data: player } = useLive<PlayerDetail>(fp?.id ? `/players/${fp.id}` : null);
  return (
    <Section title="Featured player" blurb="One player in the spotlight.">
      <label className="flex items-center gap-2 mb-3">
        <input
          type="checkbox"
          checked={!!fp}
          onChange={e => setState({ ...state, featuredPlayer: e.target.checked ? { id: 0, titleOverride: '', urlOverride: '' } : null })}
        />
        Feature a player
      </label>
      {fp && (
        <div className="space-y-2">
          <div>
            <span className="label mb-1 block">Player</span>
            {fp.id
              ? <div className="flex items-center justify-between gap-3"><PlayerCell id={fp.id} username={player?.username ?? `#${fp.id}`} name={player ? nameOf(player) : `#${fp.id}`} image={player?.profileImageName} /><button type="button" className="btn-secondary btn-sm" onClick={() => setState({ ...state, featuredPlayer: { ...fp, id: 0 } })}>Choose another</button></div>
              : <PlayerPicker label="Player to feature" onPick={p => setState({ ...state, featuredPlayer: { ...fp, id: p.id } })} />}
          </div>
          <Field label="Title instead of their name (optional)">
            <input
              value={fp.titleOverride}
              onChange={e => setState({ ...state, featuredPlayer: { ...fp, titleOverride: e.target.value } })}
              className="input"
            />
          </Field>
          <Field label="Link instead of their profile (optional)">
            <input
              value={fp.urlOverride}
              onChange={e => setState({ ...state, featuredPlayer: { ...fp, urlOverride: e.target.value } })}
              className="input"
              placeholder="https://…"
            />
          </Field>
        </div>
      )}
    </Section>
  );
}

function FeaturedRoomGroup({ state, setState, rooms }: SectionProps & { rooms: Room[] }) {
  const g = state.featuredRoomGroup;
  return (
    <Section title="Featured rooms" blurb="A row of rooms under one name.">
      <label className="flex items-center gap-2 mb-3">
        <input
          type="checkbox"
          checked={!!g}
          onChange={e => setState({ ...state, featuredRoomGroup: e.target.checked ? { name: '', featuredRooms: [] } : null })}
        />
        Feature a room group
      </label>
      {g && (
        <div className="space-y-2">
          <Field label="Group name">
            <input value={g.name} onChange={e => setState({ ...state, featuredRoomGroup: { ...g, name: e.target.value } })} className="input" placeholder="Staff picks" />
          </Field>
          <div>
            <div className="label mb-1.5">Rooms ({g.featuredRooms.length})</div>
            <div className="flex flex-col gap-1.5">
              {g.featuredRooms.map((id, i) => (
                <div key={i} className="flex items-center gap-2">
                  <select
                    value={id || ''}
                    onChange={e => {
                      const next = [...g.featuredRooms];
                      next[i] = parseInt(e.target.value || '0');
                      setState({ ...state, featuredRoomGroup: { ...g, featuredRooms: next } });
                    }}
                    className="input flex-1"
                  >
                    <option value="">Choose a room</option>
                    {rooms.map(r => <option key={r.id} value={r.id}>{r.name}, #{r.id}</option>)}
                  </select>
                  <button
                    type="button"
                    onClick={() => setState({ ...state, featuredRoomGroup: { ...g, featuredRooms: g.featuredRooms.filter((_, j) => j !== i) } })}
                    className="btn-ghost" aria-label="Remove this room"
                  >
                    <Trash />
                  </button>
                </div>
              ))}
              <button
                type="button"
                onClick={() => setState({ ...state, featuredRoomGroup: { ...g, featuredRooms: [...g.featuredRooms, 0] } })}
                className="btn-secondary self-start"
              >
                <Plus /> Add a room
              </button>
            </div>
          </div>
        </div>
      )}
    </Section>
  );
}

function InstagramImages({ state, setState }: SectionProps) {
  return (
    <Section title="Pictures" blurb="Shown on the board. The link opens when someone picks the picture.">
      <div className="flex flex-col gap-2">
        {state.instagramImages.map((img, i) => (
          <PictureRow
            key={i}
            img={img}
            onChange={next => {
              const arr = [...state.instagramImages];
              arr[i] = next;
              setState({ ...state, instagramImages: arr });
            }}
            onRemove={() => setState({ ...state, instagramImages: state.instagramImages.filter((_, j) => j !== i) })}
          />
        ))}
        <button
          type="button"
          onClick={() => setState({ ...state, instagramImages: [...state.instagramImages, { imageName: '', imageUrl: '' }] })}
          className="btn-secondary self-start"
        >
          <Plus /> Add a picture
        </button>
      </div>
    </Section>
  );
}

function PictureRow({
  img,
  noLink = false,
  onChange,
  onRemove,
}: {
  img: { imageName: string; imageUrl: string };
  noLink?: boolean;
  onChange: (next: { imageName: string; imageUrl: string }) => void;
  onRemove: () => void;
}) {
  const toast = useToast();
  const fileInput = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState(false);

  const handleFile = async (file: File) => {
    if (!file) return;
    if (!file.type.startsWith('image/')) {
      toast.push('Choose a picture.', 'error');
      return;
    }
    setUploading(true);
    try {
      const fd = new FormData();
      fd.append('file', file);
      const res = await api<{ imageName: string; imageUrl: string; bytes: number; reused: boolean }>(
        '/communityboard/instagram/upload',
        { method: 'POST', formData: fd, timeoutMs: 60_000 },
      );
      onChange({ imageName: res.imageName, imageUrl: img.imageUrl });
      toast.push('Picture added. Save the board to keep it.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setUploading(false);
      if (fileInput.current) fileInput.current.value = '';
    }
  };

  const preview = imageCdnUrl(img.imageName, 'width=128&sig=p1');

  return (
    <div className="flex items-start gap-3 border-t border-ink-800 pt-3 first:border-0 first:pt-0">
      <button
        type="button"
        className="shrink-0 size-16 rounded bg-ink-850 overflow-hidden flex items-center justify-center"
        onClick={() => fileInput.current?.click()}
        aria-label="Choose a picture"
      >
        {preview ? (
          <img src={preview} className="size-full object-cover" alt="" />
        ) : (
          <span className="text-xs text-ink-400 px-1 text-center">{uploading ? 'Uploading…' : 'Add a picture'}</span>
        )}
      </button>
      <input
        ref={fileInput}
        type="file"
        accept="image/*"
        className="hidden"
        onChange={e => { const f = e.target.files?.[0]; if (f) handleFile(f); }}
      />
      <div className="flex-1 flex flex-col gap-1.5">
        <div className="flex gap-1.5 items-center">
          <button
            type="button"
            onClick={() => fileInput.current?.click()}
            disabled={uploading}
            className="btn-secondary"
          >
            {uploading ? 'Uploading…' : preview ? 'Replace' : 'Upload'}
          </button>
          <span className="font-mono text-xs text-ink-400 truncate flex-1" title={img.imageName}>
            {img.imageName || <span className="font-sans">No picture yet</span>}
          </span>
        </div>
        {!noLink && <input
          value={img.imageUrl}
          onChange={e => onChange({ ...img, imageUrl: e.target.value })}
          placeholder="https://… (optional link)"
          aria-label="Link"
          className="input text-xs"
        />}
      </div>
      <button
        type="button"
        onClick={onRemove}
        className="btn-ghost self-start" aria-label="Remove this picture"
      >
        <Trash />
      </button>
    </div>
  );
}

function Videos({ state, setState }: SectionProps) {
  return (
    <Section
      title="Videos"
      blurb="Upload an MP4, WebM or MOV of up to 100 MB, or paste a link to a video somewhere else."
    >
      <div className="flex flex-col gap-3">
        {state.videos.map((v, i) => (
          <VideoRow
            key={i}
            video={v}
            onChange={next => {
              const arr = [...state.videos];
              arr[i] = next;
              setState({ ...state, videos: arr });
            }}
            onRemove={() => setState({ ...state, videos: state.videos.filter((_, j) => j !== i) })}
          />
        ))}
        <button
          type="button"
          onClick={() => setState({ ...state, videos: [...state.videos, { blobName: '', title: '', description: '', thumbnailBlobName: '', sourceUrl: '' }] })}
          className="btn-secondary self-start"
        >
          <Plus /> Add a video
        </button>
      </div>
    </Section>
  );
}

// Capture a still frame from a video File and return it as a JPEG Blob.
// Strategy: spin up an off-DOM <video> element, point it at a blob URL
// so the bytes never leave the page, wait for the first decoded frame
// (`loadeddata`), nudge currentTime so most encoders give us a real
// I-frame (some MP4s render black at t=0 because the first sample is
// only a P-frame referencing nothing), draw to a canvas, then export.
//
// Width is capped at 1280 so we don't end up with a 30-MB poster image
// from a 4K source — the watch renders thumbnails at ~256 px anyway.
// Returns null if the browser refuses to decode (Chrome on Linux occas-
// ionally chokes on H.265/HEVC; H.264 + VP9 cover the rest).
async function captureFirstFrame(videoFile: File): Promise<Blob | null> {
  const url = URL.createObjectURL(videoFile);
  try {
    const video = document.createElement('video');
    video.muted = true;
    video.playsInline = true;
    video.crossOrigin = 'anonymous';
    video.preload = 'auto';
    video.src = url;
    await new Promise<void>((resolve, reject) => {
      const onReady = () => { cleanup(); resolve(); };
      const onError = () => { cleanup(); reject(new Error('video decode failed')); };
      const cleanup = () => {
        video.removeEventListener('loadeddata', onReady);
        video.removeEventListener('error', onError);
      };
      video.addEventListener('loadeddata', onReady);
      video.addEventListener('error', onError);
    });
    // Seek a tenth of a second in — t=0 frames are often black with
    // certain encoders. Wait for `seeked` so we draw real bytes.
    if (video.duration && Number.isFinite(video.duration) && video.duration > 0.2) {
      await new Promise<void>((resolve) => {
        const onSeeked = () => { video.removeEventListener('seeked', onSeeked); resolve(); };
        video.addEventListener('seeked', onSeeked);
        video.currentTime = Math.min(0.1, video.duration / 2);
      });
    }
    const maxWidth = 1280;
    const ratio = Math.min(1, maxWidth / video.videoWidth);
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(2, Math.round(video.videoWidth * ratio));
    canvas.height = Math.max(2, Math.round(video.videoHeight * ratio));
    const ctx = canvas.getContext('2d');
    if (!ctx) return null;
    ctx.drawImage(video, 0, 0, canvas.width, canvas.height);
    return await new Promise<Blob | null>(resolve =>
      canvas.toBlob(b => resolve(b), 'image/jpeg', 0.88));
  } finally {
    URL.revokeObjectURL(url);
  }
}

// Single editable row for a community-board video. Mirrors
// PictureRow's click-to-upload pattern with two pickers (the
// video itself + a thumbnail). The video upload caps at 100 MB to dodge
// Cloudflare's edge limit on non-chunked POSTs — anything larger should
// be hosted externally and pasted into SourceUrl.
function VideoRow({
  video, onChange, onRemove,
}: {
  video: { blobName: string; title: string; description: string; thumbnailBlobName: string; sourceUrl: string };
  onChange: (next: typeof video) => void;
  onRemove: () => void;
}) {
  const toast = useToast();
  const videoInput = useRef<HTMLInputElement>(null);
  const thumbInput = useRef<HTMLInputElement>(null);
  const [uploadingVideo, setUploadingVideo] = useState(false);
  const [uploadingThumb, setUploadingThumb] = useState(false);
  // Auto-grab the first frame of the uploaded video and use it as the
  // thumbnail. On by default — admins almost always want this and can
  // still upload a custom thumbnail afterwards (the custom one wins
  // because it overwrites thumbnailBlobName).
  const [autoThumb, setAutoThumb] = useState(true);

  const thumbPreview = imageCdnUrl(video.thumbnailBlobName, 'width=160&sig=p1');
  // The watch fetches videos under cdn.<apex>/video/<BlobName>
  // (RecNet/CommunityBoard.txt:1068 — `String.Concat("/video/", BlobName)`).
  // Match that path here so the inline admin preview hits the same
  // route the watch does; previously we built a bare `cdn.{apex}/<name>`
  // URL which 404'd because CdnController's catch-all regex didn't
  // include video extensions.
  const videoUrl = assetCdnUrl(video.blobName ? `video/${video.blobName}` : null);

  // Video file picker to POST /communityboard/video/upload (timeout
  // generous: 100 MB at 5 MB/s is 20s of body time alone, plus S3
  // PutObject latency on cold cache). If the auto-thumbnail toggle is
  // on we extract the first frame BEFORE the upload kicks off — quick
  // (sub-second for most files) and a failure there doesn't block the
  // video upload itself; the admin can always pick a thumbnail by hand.
  const handleVideoFile = async (file: File) => {
    if (!file) return;
    if (!file.type.startsWith('video/') && !/\.(mp4|webm|mov|m4v)$/i.test(file.name)) {
      toast.push('Choose an MP4, WebM or MOV video.', 'error');
      return;
    }
    if (file.size > 100_000_000) {
      toast.push('That is over 100 MB. Put it on another site and paste the link instead.', 'error');
      return;
    }
    setUploadingVideo(true);
    try {
      // Snapshot the first frame BEFORE we lose the local File reference.
      // Store the resulting Blob — we'll upload it as a thumbnail after
      // the video upload succeeds. Captured up front so a single video
      // upload doesn't hold the spinner open while we extract a frame
      // sequentially.
      let framePromise: Promise<Blob | null> | null = null;
      if (autoThumb) framePromise = captureFirstFrame(file).catch(() => null);

      const fd = new FormData();
      fd.append('file', file);
      const res = await api<{ blobName: string; videoUrl: string; bytes: number; reused: boolean }>(
        '/communityboard/video/upload',
        { method: 'POST', formData: fd, timeoutMs: 300_000 },
      );
      let next = { ...video, blobName: res.blobName };
      toast.push('Video added. Save the board to keep it.', 'success');

      // Upload the captured frame as the thumbnail. Skipped silently if
      // the canvas grab failed (e.g. CORS-tainted decode on some
      // browsers) so the video itself isn't blocked on an optional
      // niceity.
      if (framePromise) {
        const frame = await framePromise;
        if (frame) {
          setUploadingThumb(true);
          try {
            const tfd = new FormData();
            tfd.append('file', new File([frame], `${res.blobName.replace(/\.[a-z0-9]+$/i, '')}.jpg`, { type: 'image/jpeg' }));
            const thumbRes = await api<{ blobName: string; imageUrl: string; bytes: number; reused: boolean }>(
              '/communityboard/videothumb/upload',
              { method: 'POST', formData: tfd, timeoutMs: 60_000 },
            );
            next = { ...next, thumbnailBlobName: thumbRes.blobName };
          } catch (e) {
            toast.push(`The video has no picture yet: ${(e as Error).message}`, 'error');
          } finally {
            setUploadingThumb(false);
          }
        } else {
          toast.push("Couldn't read a frame from the video. Choose a picture yourself.", 'error');
        }
      }
      onChange(next);
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setUploadingVideo(false);
      if (videoInput.current) videoInput.current.value = '';
    }
  };

  // Thumbnail file picker to POST /communityboard/videothumb/upload.
  // Separate endpoint from videos so admins don't accidentally upload a
  // 50 MB poster image (which the watch only renders ~256px wide).
  const handleThumbFile = async (file: File) => {
    if (!file) return;
    if (!file.type.startsWith('image/')) {
      toast.push('Choose a picture.', 'error');
      return;
    }
    setUploadingThumb(true);
    try {
      const fd = new FormData();
      fd.append('file', file);
      const res = await api<{ blobName: string; imageUrl: string; bytes: number; reused: boolean }>(
        '/communityboard/videothumb/upload',
        { method: 'POST', formData: fd, timeoutMs: 60_000 },
      );
      onChange({ ...video, thumbnailBlobName: res.blobName });
      toast.push('Picture added. Save the board to keep it.', 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setUploadingThumb(false);
      if (thumbInput.current) thumbInput.current.value = '';
    }
  };

  return (
    <div className="space-y-3 border-t border-ink-800 pt-3 first:border-0 first:pt-0">
      <div className="flex gap-3 items-start">
        {/* Thumbnail tile — click-to-pick like PictureRow */}
        <button
          type="button"
          className="shrink-0 size-20 rounded bg-ink-850 overflow-hidden flex items-center justify-center"
          onClick={() => thumbInput.current?.click()}
          aria-label="Choose a picture"
        >
          {thumbPreview ? (
            <img src={thumbPreview} className="size-full object-cover" alt="" />
          ) : (
            <span className="text-xs text-ink-400 px-1 text-center">{uploadingThumb ? 'Uploading…' : 'Add a picture'}</span>
          )}
        </button>
        <input
          ref={thumbInput}
          type="file"
          accept="image/*"
          className="hidden"
          onChange={e => { const f = e.target.files?.[0]; if (f) handleThumbFile(f); }}
        />

        <div className="flex-1 flex flex-col gap-1.5">
          <input
            value={video.title}
            onChange={e => onChange({ ...video, title: e.target.value })}
            placeholder="Title"
            aria-label="Video title"
            className="input text-xs"
          />
          <textarea
            value={video.description}
            onChange={e => onChange({ ...video, description: e.target.value })}
            placeholder="Description"
            aria-label="Video description"
            rows={2}
            className="input text-xs"
          />
        </div>

        <button
          type="button"
          onClick={onRemove}
          className="btn-ghost self-start"
          title="Remove video"
        >
          <Trash />
        </button>
      </div>

      {/* Video file row + native preview if we have a blob to play */}
      <div className="flex flex-col gap-1.5">
        <div className="flex gap-1.5 items-center flex-wrap">
          <button
            type="button"
            onClick={() => videoInput.current?.click()}
            disabled={uploadingVideo}
            className="btn-secondary"
          >
            {uploadingVideo ? 'Uploading…' : video.blobName ? 'Replace video' : 'Upload video'}
          </button>
          <input
            ref={videoInput}
            type="file"
            accept="video/mp4,video/webm,video/quicktime,.mp4,.webm,.mov,.m4v"
            className="hidden"
            onChange={e => { const f = e.target.files?.[0]; if (f) handleVideoFile(f); }}
          />
          {/* Auto-thumbnail toggle. Lives next to the upload button so
              the admin sets it BEFORE clicking — checking it after the
              upload is too late, the File reference is gone. */}
          <label className="flex items-center gap-2 text-[13px]" title="Capture the first decoded frame from the uploaded video and store it as the thumbnail.">
            <input
              type="checkbox"
              checked={autoThumb}
              onChange={e => setAutoThumb(e.target.checked)}
            />
            Use its first frame as the picture
          </label>
          <span className="font-mono text-xs text-ink-400 truncate flex-1" title={video.blobName}>
            {video.blobName || <span className="font-sans">No video uploaded</span>}
          </span>
          {video.blobName && (
            <button
              type="button"
              onClick={() => onChange({ ...video, blobName: '' })}
              className="btn-ghost py-0.5 px-1.5 text-danger"
              title="Clear uploaded video"
            >Clear</button>
          )}
        </div>
        {videoUrl && (
          <video
            src={videoUrl}
            controls
            preload="metadata"
            className="w-full max-h-48 rounded bg-black"
          />
        )}
      </div>

      <input
        value={video.sourceUrl}
        onChange={e => onChange({ ...video, sourceUrl: e.target.value })}
        placeholder="https://… (only for a video somewhere else)"
        aria-label="Link to the video"
        className="input text-xs"
      />
    </div>
  );
}

function Section({ title, blurb, children }: { title: string; blurb: string; children: React.ReactNode }) {
  return <Panel title={title}><p className="-mt-2 mb-3 text-[13px] text-ink-400">{blurb}</p>{children}</Panel>;
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="flex flex-col gap-1">
      <span className="label">{label}</span>
      {children}
    </label>
  );
}
