import { useEffect, useRef, useState } from 'react';
import { Download, ExternalLink, FileText, Images, Search, UserRound, UserX } from 'lucide-react';
import { ApiError, assignFace, contentUrl, mergePeople, updatePerson, type PersonSummary, faceImageUrl, getFile, getFileText, pdfUrl, previewUrl, type FileFace, type FileDetails, type SearchResult } from '@/api/nunam';
import { Blurred } from '@/components/Blurred';
import { CopyPathButton } from '@/components/CopyPathButton';
import { FileIcon } from '@/components/FileIcon';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Skeleton } from '@/components/ui/skeleton';
import { formatBytes, formatDateTime } from '@/lib/format';
import { personQuery } from '@/lib/people';
import { useExplicitImages } from '@/lib/explicitImages';
import { safetyLabels } from '@/lib/safety';

const metadataLabels: Record<string, string> = {
  pages: 'Pages',
  title: 'Title',
  author: 'Author',
  subject: 'Subject',
  words: 'Words',
  sheets: 'Sheets',
  slides: 'Slides',
  encrypted: 'Encrypted',
  width: 'Width',
  height: 'Height',
  cameraMake: 'Camera make',
  cameraModel: 'Camera model',
  takenAt: 'Taken',
  latitude: 'Latitude',
  longitude: 'Longitude',
  artists: 'Artists',
  album: 'Album',
  year: 'Year',
  track: 'Track',
  genres: 'Genres',
  durationSeconds: 'Duration',
  bitrateKbps: 'Bitrate',
  sampleRate: 'Sample rate',
  channels: 'Channels',
  frameRate: 'Frame rate',
  videoCodec: 'Video codec',
  audioCodec: 'Audio codec',
  container: 'Container',
  createdAt: 'Recorded',
};

function formatMetadata(key: string, value: unknown): string {
  if (Array.isArray(value)) return value.join(', ');
  if (key === 'durationSeconds' && typeof value === 'number') {
    const minutes = Math.floor(value / 60);
    return `${minutes}:${String(Math.round(value % 60)).padStart(2, '0')}`;
  }
  if (key === 'bitrateKbps') return `${value} kbps`;
  if (key === 'sampleRate') return `${value} Hz`;
  if (key === 'width' || key === 'height') return `${value} px`;
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  return String(value);
}

// Formats browsers commonly play; anything else offers a download instead of a player that can only fail.
const playableVideo = new Set(['.mp4', '.m4v', '.webm', '.ogv', '.mov', '.mkv']);
const playableAudio = new Set(['.mp3', '.m4a', '.aac', '.ogg', '.oga', '.opus', '.flac', '.wav', '.weba']);
const playableVideoTypes = new Set(['video/mp4', 'video/webm', 'video/ogg', 'video/quicktime', 'video/x-matroska']);
const playableAudioTypes = new Set([
  'audio/mpeg', 'audio/mp4', 'audio/aac', 'audio/ogg', 'audio/flac', 'audio/x-flac', 'audio/wav', 'audio/x-wav', 'audio/wave', 'audio/webm',
]);

/** The contents decide when the indexer sniffed them, so a misnamed MP4 still plays. */
function mediaKind({ mediaType, extension }: FileDetails): 'video' | 'audio' | null {
  if (mediaType && playableVideoTypes.has(mediaType)) return 'video';
  if (mediaType && playableAudioTypes.has(mediaType)) return 'audio';
  const ext = extension?.toLowerCase() ?? '';
  return playableVideo.has(ext) ? 'video' : playableAudio.has(ext) ? 'audio' : null;
}

const isPdf = (details: FileDetails) => details.extension?.toLowerCase() === '.pdf';

/** True when the preview shows the file itself, which makes the preview image redundant. */
const showsFile = (details: FileDetails) =>
  details.canOpen && ((details.fileType === 'video' && mediaKind(details) !== null) || isPdf(details));

const wide = (details: FileDetails | null) => !!details && ((details.canOpen && isPdf(details)) || details.canConvert);

const cantOpen = "its machine is offline, or its settings don't let files be opened from the UI.";

function PdfFrame({ src, title, waiting }: { src: string; title: string; waiting: string }) {
  const [loaded, setLoaded] = useState(false);
  return (
    <div className="relative mb-4 h-[70vh] w-full">
      {!loaded && (
        <p className="absolute inset-0 flex items-center justify-center rounded-md border bg-muted/40 text-sm text-muted-foreground">
          {waiting}
        </p>
      )}
      <iframe src={src} title={title} onLoad={() => setLoaded(true)} className="size-full rounded-md border" />
    </div>
  );
}

function PdfViewer({ details }: { details: FileDetails }) {
  if (!isPdf(details)) return null;
  if (!details.canOpen) return <p className="mb-4 text-sm text-muted-foreground">Can't show the whole PDF here: {cantOpen}</p>;
  return <PdfFrame src={contentUrl(details.id)} title={details.fileName} waiting="Loading…" />;
}

/** Office documents are converted on the server, which takes a few seconds, so only on request. */
function DocumentPreview({ details }: { details: FileDetails }) {
  const [requested, setRequested] = useState(false);
  if (!details.canConvert) return null;
  if (requested) return <PdfFrame src={pdfUrl(details.id)} title={details.fileName} waiting="Making a preview…" />;
  return (
    <div className="mb-4 flex items-center gap-3 rounded-md border px-3 py-2.5">
      <Button variant="outline" size="sm" onClick={() => setRequested(true)}>
        <FileText />
        Load preview
      </Button>
      <p className="text-sm text-muted-foreground">Shows the document as its pages look. The server converts it, which takes a few seconds.</p>
    </div>
  );
}

function FullText({ details }: { details: FileDetails }) {
  const [text, setText] = useState<string | null>(null);
  const [state, setState] = useState<'idle' | 'loading' | 'failed'>('idle');

  const showAll = () => {
    setState('loading');
    getFileText(details.id)
      .then((all) => {
        setText(all);
        setState('idle');
      })
      .catch(() => setState('failed'));
  };

  const shown = text ?? details.content;
  return (
    <section>
      <h3 className="mb-1.5 flex items-baseline gap-2 text-xs font-medium tracking-wide text-muted-foreground uppercase">
        Text{text === null && details.contentTruncated && ` (first ${details.content!.length.toLocaleString()} of ${details.contentLength.toLocaleString()} characters)`}
        {text === null && details.contentTruncated && (
          <Button variant="link" size="sm" className="h-auto p-0 text-xs normal-case" disabled={state === 'loading'} onClick={showAll}>
            {state === 'loading' ? 'Loading…' : 'Show all'}
          </Button>
        )}
        {state === 'failed' && <span className="normal-case text-destructive">Couldn't load the rest.</span>}
      </h3>
      <pre className="max-h-80 overflow-auto rounded-md border bg-muted/40 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap">
        {shown}
      </pre>
    </section>
  );
}

function MediaPlayer({ details }: { details: FileDetails }) {
  const [failed, setFailed] = useState(false);
  const kind = mediaKind(details);
  const isMedia = details.fileType === 'video' || details.fileType === 'audio';

  if (!isMedia) return null;
  if (!details.canOpen) {
    return (
      <p className="mb-4 text-sm text-muted-foreground">
        Can't play this file here: {cantOpen}
      </p>
    );
  }
  if (!kind) {
    return <p className="mb-4 text-sm text-muted-foreground">Browsers can't play {details.extension ?? 'this'} files. Download it to play it.</p>;
  }
  if (failed) {
    return (
      <p className="mb-4 text-sm text-destructive">
        Couldn't play this file. The browser may not support how it's encoded, or the machine stopped sending it. Download it to play it.
      </p>
    );
  }

  const src = contentUrl(details.id);
  return kind === 'video' ? (
    <video
      key={details.id}
      src={src}
      controls
      preload="metadata"
      poster={details.hasPreview ? previewUrl(details.id, 1024) : undefined}
      onError={() => setFailed(true)}
      className="mx-auto mb-4 max-h-[60vh] w-full rounded-md border bg-black"
    />
  ) : (
    <audio key={details.id} src={src} controls preload="metadata" onError={() => setFailed(true)} className="mb-4 w-full" />
  );
}

function FaceTile({ face, blurred, onHover, onSearch, onChanged }: {
  face: FileFace;
  blurred: boolean;
  onHover: (id: string | null) => void;
  onSearch: (query: string) => void;
  onChanged: (face: FileFace) => void;
}) {
  const [naming, setNaming] = useState(false);
  const [name, setName] = useState('');
  const nameInput = useRef<HTMLInputElement>(null);
  const [error, setError] = useState<string | null>(null);

  const assign = async (to: { name?: string }) => {
    setError(null);
    try {
      onChanged(await assignFace(face.id, to));
      setNaming(false);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not save.');
    }
  };

  /** Names the face's unnamed group as a whole; a name someone already has means the group is them. */
  const nameGroup = async (personId: string, newName: string) => {
    setError(null);
    try {
      await updatePerson(personId, { name: newName });
      onChanged({ ...face, personName: newName });
      setNaming(false);
    } catch (e) {
      if (!(e instanceof ApiError && e.status === 409)) {
        setError(e instanceof Error ? e.message : 'Could not save.');
        return;
      }
      const existing = e.body as PersonSummary;
      try {
        await mergePeople(personId, existing.id);
        onChanged({ ...face, personId: existing.id, personName: existing.name });
        setNaming(false);
      } catch (merge) {
        setError(merge instanceof Error ? merge.message : 'Could not merge.');
      }
    }
  };

  return (
    <li className="w-20" onMouseEnter={() => onHover(face.id)} onMouseLeave={() => onHover(null)}>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <button type="button" className="block w-full text-left" title={face.personName ?? 'Unknown'}>
            <span className="block overflow-hidden rounded-md border">
              <img src={faceImageUrl(face.id, 160)} alt="" className={`aspect-square w-full object-cover ${blurred ? 'scale-110 blur-lg' : ''}`} loading="lazy" />
            </span>
            <span className={`mt-1 block truncate text-xs ${face.personName ? '' : 'text-muted-foreground'}`}>
              {face.personName ?? (face.personId ? 'Unnamed' : 'Unknown')}
            </span>
          </button>
        </DropdownMenuTrigger>
        {/* The menu holds focus while open, so the name box it opens only gets it once the menu has closed. */}
        <DropdownMenuContent
          align="start"
          className="min-w-52"
          onCloseAutoFocus={(e) => {
            if (!nameInput.current) return;
            e.preventDefault();
            nameInput.current.focus();
          }}
        >
          <DropdownMenuItem onSelect={() => onSearch(`face:${face.id}`)}><Search />Similar faces</DropdownMenuItem>
          {face.personId && (
            <DropdownMenuItem onSelect={() => onSearch(personQuery({ id: face.personId!, name: face.personName }))}>
              <UserRound />All photos of {face.personName ?? 'this person'}
            </DropdownMenuItem>
          )}
          <DropdownMenuSeparator />
          <DropdownMenuItem onSelect={() => setNaming(true)}><UserRound />{face.personName ? 'Someone else…' : 'Name this person…'}</DropdownMenuItem>
          {face.personId && <DropdownMenuItem onSelect={() => void assign({})}><UserX />Not {face.personName ?? 'this person'}</DropdownMenuItem>}
        </DropdownMenuContent>
      </DropdownMenu>
      {naming && (
        <form
          className="mt-1"
          onSubmit={(e) => {
            e.preventDefault();
            const typed = name.trim();
            if (!typed) return;
            if (face.personId && !face.personName) void nameGroup(face.personId, typed);
            else void assign({ name: typed });
          }}
        >
          <Input ref={nameInput} value={name} onChange={(e) => setName(e.target.value)} onKeyDown={(e) => e.key === 'Escape' && setNaming(false)}
            onBlur={() => !name.trim() && setNaming(false)} placeholder="Name" maxLength={100} className="h-7 px-1.5 text-xs" />
        </form>
      )}
      {error && <p className="mt-1 text-xs text-destructive">{error}</p>}
    </li>
  );
}

function Row({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <>
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 break-words">{children}</dd>
    </>
  );
}

export function PreviewModal({ result, onClose, onSearch }: {
  result: SearchResult | null;
  onClose: () => void;
  onSearch: (query: string) => void;
}) {
  const [loaded, setLoaded] = useState<{ id: string; details: FileDetails | null; error: string | null } | null>(null);
  const [hoverFace, setHoverFace] = useState<string | null>(null);
  const [revealedId, setRevealedId] = useState<string | null>(null);
  const explicitImages = useExplicitImages();

  useEffect(() => {
    if (!result) return;
    const controller = new AbortController();
    getFile(result.id, controller.signal)
      .then((details) => setLoaded({ id: result.id, details, error: null }))
      .catch(() => {
        if (!controller.signal.aborted) {
          setLoaded({ id: result.id, details: null, error: 'Could not load the file details.' });
        }
      });
    return () => controller.abort();
  }, [result]);

  const current = loaded && result && loaded.id === result.id ? loaded : null;
  const details = current?.details ?? null;
  const error = current?.error ?? null;
  // One click reveals the preview, the video and the faces together.
  const explicit = (details?.safety ?? result?.safety) === 'explicit';
  const revealed = revealedId !== null && revealedId === result?.id;
  const reveal = () => setRevealedId(result?.id ?? null);
  const blurred = explicit && explicitImages !== 'show' && !revealed;

  const location = details?.metadata?.latitude !== undefined && details?.metadata?.longitude !== undefined
    ? `${details.metadata.latitude},${details.metadata.longitude}`
    : null;

  return (
    <Dialog open={result !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent
        className={`flex max-h-[90vh] flex-col gap-0 overflow-hidden p-0 ${wide(details) ? 'sm:max-w-5xl' : 'sm:max-w-3xl'}`}
      >
        {result && (
          <>
            <DialogHeader className="border-b px-5 py-4 text-left">
              <DialogTitle className="flex items-center gap-2 pr-8">
                <FileIcon type={result.fileType} className="size-5 shrink-0 text-muted-foreground" />
                <span className="truncate">{result.fileName}</span>
              </DialogTitle>
              <DialogDescription className="flex items-center gap-1 font-mono text-xs">
                <Badge variant="outline" className="font-sans font-normal">{result.machine}</Badge>
                <span className="truncate" title={result.path}>{result.path}</span>
                <CopyPathButton path={result.path} />
                {details?.canOpen && isPdf(details) && (
                  <Button variant="ghost" size="icon-sm" asChild>
                    <a href={contentUrl(result.id)} target="_blank" rel="noreferrer" aria-label="Open in a new tab" title="Open in a new tab">
                      <ExternalLink />
                    </a>
                  </Button>
                )}
                {details?.hasImageEmbedding && (
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label="Similar images"
                    title="Similar images"
                    onClick={() => onSearch(`like:${result.id}`)}
                  >
                    <Images />
                  </Button>
                )}
                {details?.canOpen && (
                  <Button variant="ghost" size="icon-sm" asChild>
                    <a href={contentUrl(result.id, true)} download aria-label="Download" title="Download">
                      <Download />
                    </a>
                  </Button>
                )}
              </DialogDescription>
            </DialogHeader>

            <div className="flex-1 overflow-y-auto px-5 py-4">
              {details && (
                <Blurred explicit={explicit && details.fileType === 'video'} label="See video" revealed={revealed} onReveal={reveal} className="mb-4 rounded-md">
                  <MediaPlayer key={details.id} details={details} />
                </Blurred>
              )}
              {details && <PdfViewer key={details.id} details={details} />}
              {details && <DocumentPreview key={details.id} details={details} />}
              {result.hasPreview && !(details && showsFile(details)) && (
                <div className="relative mx-auto mb-4 w-fit">
                  <Blurred explicit={explicit} revealed={revealed} onReveal={reveal} className="rounded-md">
                    <img
                      src={previewUrl(result.id, 1024)}
                      alt={details?.description ?? result.fileName}
                      className="block max-h-[50vh] rounded-md border object-contain"
                    />
                  </Blurred>
                  {details?.faces.filter((f) => f.id === hoverFace).map((f) => (
                    <span
                      key={f.id}
                      className="pointer-events-none absolute rounded-sm border-2 border-white shadow-[0_0_0_1px_rgba(0,0,0,0.6)]"
                      style={{ left: `${f.x * 100}%`, top: `${f.y * 100}%`, width: `${f.width * 100}%`, height: `${f.height * 100}%` }}
                    />
                  ))}
                </div>
              )}

              {error && <p className="text-sm text-destructive">{error}</p>}
              {!details && !error && (
                <div className="space-y-2">
                  <Skeleton className="h-4 w-2/3" />
                  <Skeleton className="h-4 w-1/2" />
                  <Skeleton className="h-24 w-full" />
                </div>
              )}

              {details && (
                <div className="space-y-5">
                  {details.faces.length > 0 && (
                    <section>
                      <h3 className="mb-1.5 text-xs font-medium tracking-wide text-muted-foreground uppercase">People</h3>
                      <ul className="flex flex-wrap gap-3">
                        {details.faces.map((face) => (
                          <FaceTile
                            key={face.id}
                            face={face}
                            blurred={blurred}
                            onHover={setHoverFace}
                            onSearch={onSearch}
                            onChanged={(changed) => setLoaded((l) => l?.details
                              ? { ...l, details: { ...l.details, faces: l.details.faces.map((x) => (x.id === changed.id ? changed : x)) } }
                              : l)}
                          />
                        ))}
                      </ul>
                    </section>
                  )}
                  {details.description && (
                    <section>
                      <h3 className="mb-1 text-xs font-medium tracking-wide text-muted-foreground uppercase">What it shows</h3>
                      <p className="text-sm leading-relaxed">{details.description}</p>
                      {details.descriptionModel && (
                        <p className="mt-1 text-xs text-muted-foreground">
                          Written by {details.descriptionModel}
                          {details.descriptionProvider && ` through ${details.descriptionProvider}`}
                          {details.describedAt && `, ${formatDateTime(details.describedAt)}`}
                        </p>
                      )}
                    </section>
                  )}

                  <section>
                    <h3 className="mb-1.5 text-xs font-medium tracking-wide text-muted-foreground uppercase">Details</h3>
                    <dl className="grid grid-cols-[minmax(7rem,auto)_1fr] gap-x-4 gap-y-1 text-sm">
                      <Row label="Size">{formatBytes(details.sizeBytes)}</Row>
                      <Row label="Modified">{formatDateTime(details.modifiedAt)}</Row>
                      <Row label="Created">{formatDateTime(details.createdAt)}</Row>
                      <Row label="Indexed">{formatDateTime(details.indexedAt)}</Row>
                      {details.safety && (
                        <Row label="Rating">
                          {safetyLabels[details.safety]}
                          <span className="text-muted-foreground">
                            {details.safetySource === 'vision' ? ', by the vision model' : ', by the built-in classifier'}
                            {details.safetyScore != null && ` (nudity ${Math.round(details.safetyScore * 100)}%)`}
                          </span>
                        </Row>
                      )}
                      {Object.entries(details.metadata ?? {})
                        .filter(([key]) => key !== 'latitude' && key !== 'longitude')
                        .map(([key, value]) => (
                          <Row key={key} label={metadataLabels[key] ?? key}>{formatMetadata(key, value)}</Row>
                        ))}
                      {location && (
                        <Row label="Location">
                          <a
                            href={`https://www.openstreetmap.org/?mlat=${details.metadata!.latitude}&mlon=${details.metadata!.longitude}#map=15/${details.metadata!.latitude}/${details.metadata!.longitude}`}
                            target="_blank"
                            rel="noreferrer"
                            className="underline underline-offset-2"
                          >
                            {location}
                          </a>
                        </Row>
                      )}
                    </dl>
                  </section>

                  {details.content && <FullText key={details.id} details={details} />}
                </div>
              )}
            </div>
          </>
        )}
      </DialogContent>
    </Dialog>
  );
}
