import { useEffect, useMemo, useState } from 'react';
import { ArrowLeft, ChevronRight, Folder, Server } from 'lucide-react';
import {
  getDiskUsage,
  getFile,
  getLargestFiles,
  getMachines,
  type DiskUsage,
  type FileType,
  type MachineSummary,
  type SearchResult,
  type UsageEntry,
} from '@/api/nunam';
import { CopyPathButton } from '@/components/CopyPathButton';
import { FileIcon } from '@/components/FileIcon';
import { PreviewModal } from '@/components/PreviewModal';
import { Button } from '@/components/ui/button';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { formatBytes } from '@/lib/format';
import { Treemap } from './Treemap';
import { fileTiles, folderTiles } from './treemapTiles';
import { formatShare, typeColor, typeName } from './usageTypes';

const selectClass =
  'h-8 rounded-md border bg-transparent px-2 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50';

const legendOrder: FileType[] = ['video', 'image', 'document', 'audio', 'other'];

/** Files drawn in the flat view; the rest share one tile. */
const CHARTED_FILES = 200;
const LISTED_FILES = 50;

type ChartView = 'folders' | 'files';
const VIEW_KEY = 'nunam.usage.view';

function storedView(): ChartView {
  return localStorage.getItem(VIEW_KEY) === 'files' ? 'files' : 'folders';
}

function join(base: string | null, segments: string[], separator: string): string {
  let path = base ?? '';
  for (const segment of segments) {
    path = path === '' ? segment : path.endsWith(separator) ? path + segment : path + separator + segment;
  }
  return path;
}

function usagePath(machineId: string | null, path: string | null) {
  const query = new URLSearchParams();
  if (machineId) query.set('machine', machineId);
  if (machineId && path) query.set('path', path);
  const search = query.toString();
  return search ? `/usage?${search}` : '/usage';
}

/** Where the space goes on every machine, or one: its watch folders and their folders by size, as a treemap and a table. */
export function DiskUsagePage({ machineId, path, onNavigate, onSearch }: {
  machineId: string | null;
  path: string | null;
  onNavigate: (path: string) => void;
  onSearch: (query: string) => void;
}) {
  const [machines, setMachines] = useState<MachineSummary[] | null>(null);
  const [loaded, setLoaded] = useState<{ key: string; usage: DiskUsage } | null>(null);
  const [largest, setLargest] = useState<{ key: string; files: SearchResult[] } | null>(null);
  const [error, setError] = useState<{ key: string; message: string } | null>(null);
  const [preview, setPreview] = useState<SearchResult | null>(null);
  const [view, setView] = useState<ChartView>(storedView);

  const changeView = (next: ChartView) => {
    setView(next);
    localStorage.setItem(VIEW_KEY, next);
  };

  useEffect(() => {
    const controller = new AbortController();
    getMachines(controller.signal).then(setMachines, () => setMachines([]));
    return () => controller.abort();
  }, []);

  const machine = machineId;
  const key = `${machine}|${path ?? ''}`;

  useEffect(() => {
    const controller = new AbortController();
    getDiskUsage(machine, path, controller.signal).then(
      (usage) => setLoaded({ key, usage }),
      (e: Error) => { if (e.name !== 'AbortError') setError({ key, message: e.message }); });
    getLargestFiles(machine, path, CHARTED_FILES, controller.signal).then(
      (files) => setLargest({ key, files }),
      () => {});
    return () => controller.abort();
  }, [machine, path, key]);

  const usage = loaded?.usage ?? null;
  const stale = loaded?.key !== key;
  const largestHere = largest?.key === key ? largest.files : null;

  const tiles = useMemo(() => {
    if (!usage) return [];
    if (view === 'folders') return folderTiles(usage.entries, usage.rest);
    return largestHere ? fileTiles(largestHere, usage.bytes, usage.files, usage.path, usage.separator, usage.machineId === null) : [];
  }, [usage, view, largestHere]);
  const failed = error?.key === key ? error.message : null;

  const openSegments = (segments: string[]) => {
    if (!usage) return;
    // Across machines the first segment is the machine's id and the second a watch folder's full path.
    if (usage.machineId === null) onNavigate(usagePath(segments[0], segments[1] ?? null));
    else onNavigate(usagePath(usage.machineId, join(usage.path, segments, usage.separator)));
  };

  const openFile = (fileId: string) => {
    const known = largest?.files.find((f) => f.id === fileId);
    if (known) { setPreview(known); return; }
    getFile(fileId).then((f) => setPreview({
      id: f.id, fileName: f.fileName, path: f.path, machine: f.machine, fileType: f.fileType, extension: f.extension,
      sizeBytes: f.sizeBytes, modifiedAt: f.modifiedAt, snippet: null, description: f.description,
      descriptionModel: f.descriptionModel, hasPreview: f.hasPreview, score: null, similarity: null, safety: f.safety,
    }), () => {});
  };

  const crumbs = useMemo(() => {
    if (!usage?.path || !usage.root) return [];
    const root = usage.root;
    const prefix = root.endsWith(usage.separator) ? root : root + usage.separator;
    const below = usage.path === root ? [] : usage.path.slice(prefix.length).split(usage.separator).filter(Boolean);
    return [
      { name: root, path: root },
      ...below.map((name, i) => ({ name, path: join(root, below.slice(0, i + 1), usage.separator) })),
    ];
  }, [usage]);

  if (machines && machines.length === 0) {
    return <p className="mx-auto max-w-6xl px-4 py-6 text-sm text-muted-foreground">No machines are indexed yet.</p>;
  }

  return (
    <div className="mx-auto max-w-6xl px-4 py-4">
      <div className="mb-3 flex flex-wrap items-center gap-3">
        <Button variant="ghost" size="sm" onClick={() => onNavigate('/')}><ArrowLeft />Search</Button>
        <h1 className="text-base font-semibold">Disk usage</h1>
        <select
          aria-label="Machine"
          className={`${selectClass} ml-auto`}
          value={machine ?? ''}
          onChange={(e) => onNavigate(usagePath(e.target.value || null, null))}
        >
          <option value="">All machines</option>
          {machines?.map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
        </select>
      </div>

      {usage && (
        <nav aria-label="Folder" className="mb-1 flex min-w-0 flex-wrap items-center gap-0.5 text-sm">
          {usage.machine === null
            ? <span className="px-1 font-medium" aria-current="page">All machines</span>
            : (
              <>
                <button type="button" className="rounded px-1 hover:bg-muted" onClick={() => onNavigate(usagePath(null, null))}>All machines</button>
                <ChevronRight className="size-3.5 shrink-0 text-muted-foreground" />
                {usage.path
                  ? <button type="button" className="rounded px-1 hover:bg-muted" onClick={() => onNavigate(usagePath(machine, null))}>{usage.machine}</button>
                  : <span className="px-1 font-medium" aria-current="page">{usage.machine}</span>}
              </>
            )}
          {crumbs.map((c, i) => (
            <span key={c.path} className="flex min-w-0 items-center gap-0.5">
              <ChevronRight className="size-3.5 shrink-0 text-muted-foreground" />
              {i === crumbs.length - 1
                ? <span className="truncate px-1 font-medium" aria-current="page">{c.name}</span>
                : <button type="button" className="truncate rounded px-1 hover:bg-muted" onClick={() => machine && onNavigate(usagePath(machine, c.path))}>{c.name}</button>}
            </span>
          ))}
          {usage.path && <CopyPathButton path={usage.path} />}
        </nav>
      )}

      {failed && <p role="alert" className="mb-3 text-sm text-destructive">{failed}</p>}
      {!usage && !failed && <p className="text-sm text-muted-foreground">Loading…</p>}

      {usage && (
        <div className={stale ? 'opacity-60 transition-opacity' : undefined}>
          <p className="mb-3 text-sm text-muted-foreground tabular-nums">
            <span className="font-medium text-foreground">{formatBytes(usage.bytes)}</span> in {usage.files.toLocaleString()} {usage.files === 1 ? 'file' : 'files'}.
            {' '}Only indexed files under each machine’s watch folders count, so excluded folders aren’t included.
          </p>

          {usage.entries.length === 0
            ? <p className="text-sm text-muted-foreground">{usage.path ? 'No indexed files in this folder.' : usage.machineId ? 'This machine has no watch folders reported yet.' : 'No machines are indexed yet.'}</p>
            : (
              <>
                <div className="mb-2 flex flex-wrap items-center gap-x-4 gap-y-2">
                  <ul className="flex flex-1 flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground" aria-label="Colours">
                    {legendOrder.map((t) => (
                      <li key={t} className="flex items-center gap-1.5">
                        <span className="size-2.5 rounded-[2px]" style={{ background: typeColor[t] }} />{typeName[t]}
                      </li>
                    ))}
                    <li>
                      {view === 'folders'
                        ? 'Folders are paler and take the colour of what fills most of them.'
                        : `The ${Math.min(CHARTED_FILES, usage.files).toLocaleString()} largest files, wherever they are under this folder.`}
                    </li>
                  </ul>
                  <ToggleGroup
                    type="single"
                    variant="outline"
                    size="sm"
                    value={view}
                    onValueChange={(value) => value && changeView(value as ChartView)}
                    aria-label="Chart"
                  >
                    <ToggleGroupItem value="folders" className="px-3">Folders</ToggleGroupItem>
                    <ToggleGroupItem value="files" className="px-3">Files</ToggleGroupItem>
                  </ToggleGroup>
                </div>
                <Treemap key={`${usage.machineId ?? ''}|${usage.path ?? ''}|${view}`} tiles={tiles} total={usage.bytes} onOpenFolder={openSegments} onOpenFile={openFile} />
              </>
            )}

          {usage.entries.length > 0 && (
            <div className="mt-6 grid gap-8 lg:grid-cols-[minmax(0,1fr)_20rem]">
              <EntryTable usage={usage} onOpenFolder={openSegments} onOpenFile={openFile} />
              <TypeList usage={usage} />
            </div>
          )}

          {largestHere && largestHere.length > 0 && (
            <section className="mt-8">
              <h2 className="mb-2 text-sm font-semibold">Largest files</h2>
              <ol className="divide-y text-sm">
                {largestHere.slice(0, LISTED_FILES).map((f) => (
                  <li key={f.id}>
                    <button type="button" className="flex w-full items-center gap-3 px-1 py-1.5 text-left hover:bg-muted/60" onClick={() => setPreview(f)}>
                      <FileIcon type={f.fileType} className="size-4 shrink-0 text-muted-foreground" />
                      <span className="min-w-0 flex-1">
                        <span className="block truncate">{f.fileName}</span>
                        <span className="block truncate text-xs text-muted-foreground">{f.path}</span>
                      </span>
                      <span className="shrink-0 tabular-nums">{formatBytes(f.sizeBytes)}</span>
                    </button>
                  </li>
                ))}
              </ol>
            </section>
          )}
        </div>
      )}

      <PreviewModal result={preview} onClose={() => setPreview(null)} onSearch={onSearch} />
    </div>
  );
}

function ShareBar({ share, color }: { share: number; color?: string }) {
  return (
    <div className="h-1.5 w-full rounded-full bg-muted">
      <div className="h-full rounded-full" style={{ width: `${Math.max(share * 100, share > 0 ? 1 : 0)}%`, background: color ?? 'var(--foreground)' }} />
    </div>
  );
}

function EntryTable({ usage, onOpenFolder, onOpenFile }: {
  usage: DiskUsage;
  onOpenFolder: (segments: string[]) => void;
  onOpenFile: (fileId: string) => void;
}) {
  const open = (e: UsageEntry) => {
    if (e.isFolder) onOpenFolder([e.machineId ?? e.name]);
    else if (e.fileId) onOpenFile(e.fileId);
  };
  return (
    <section className="min-w-0 overflow-x-auto">
      <table className="w-full min-w-[32rem] text-left text-sm tabular-nums">
        <thead className="text-xs text-muted-foreground">
          <tr className="border-b">
            <th className="py-2 pr-4 font-medium">Name</th>
            <th className="py-2 pr-4 text-right font-medium">Size</th>
            <th className="w-40 py-2 pr-4 font-medium">Share</th>
            <th className="py-2 text-right font-medium">Files</th>
          </tr>
        </thead>
        <tbody>
          {usage.entries.map((e) => {
            const share = usage.bytes > 0 ? e.bytes / usage.bytes : 0;
            return (
              <tr key={e.machineId ?? e.name} className="border-b last:border-0 hover:bg-muted/50">
                <td className="max-w-0 py-1.5 pr-4">
                  <button type="button" className="flex w-full min-w-0 items-center gap-2 text-left" onClick={() => open(e)}>
                    {usage.machineId === null
                      ? <Server className="size-4 shrink-0 text-muted-foreground" />
                      : e.isFolder
                      ? <Folder className="size-4 shrink-0 text-muted-foreground" />
                      : <FileIcon type={e.fileType ?? 'other'} className="size-4 shrink-0 text-muted-foreground" />}
                    <span className="truncate">{e.name}</span>
                  </button>
                </td>
                <td className="py-1.5 pr-4 text-right whitespace-nowrap">{formatBytes(e.bytes)}</td>
                <td className="py-1.5 pr-4">
                  <div className="flex items-center gap-2">
                    <ShareBar share={share} color={e.fileType ? typeColor[e.fileType] : undefined} />
                    <span className="w-11 shrink-0 text-right text-xs text-muted-foreground">{formatShare(share)}</span>
                  </div>
                </td>
                <td className="py-1.5 text-right text-muted-foreground">{e.files.toLocaleString()}</td>
              </tr>
            );
          })}
          {usage.rest && (
            <tr className="text-muted-foreground">
              <td className="py-1.5 pr-4">{usage.rest.items.toLocaleString()} smaller {usage.rest.items === 1 ? 'item' : 'items'}</td>
              <td className="py-1.5 pr-4 text-right whitespace-nowrap">{formatBytes(usage.rest.bytes)}</td>
              <td className="py-1.5 pr-4" />
              <td className="py-1.5 text-right">{usage.rest.files.toLocaleString()}</td>
            </tr>
          )}
        </tbody>
      </table>
    </section>
  );
}

function TypeList({ usage }: { usage: DiskUsage }) {
  if (usage.types.length === 0) return null;
  return (
    <section>
      <h2 className="mb-2 text-sm font-semibold">By extension</h2>
      <ul className="space-y-2 text-sm tabular-nums">
        {usage.types.map((t) => {
          const share = usage.bytes > 0 ? t.bytes / usage.bytes : 0;
          return (
            <li key={t.extension}>
              <div className="flex items-baseline gap-2">
                <span className="size-2.5 shrink-0 self-center rounded-[2px]" style={{ background: typeColor[t.fileType] }} />
                <span className="min-w-0 flex-1 truncate">{t.extension || 'No extension'}</span>
                <span>{formatBytes(t.bytes)}</span>
                <span className="w-11 text-right text-xs text-muted-foreground">{formatShare(share)}</span>
              </div>
              <div className="mt-1 pl-4.5"><ShareBar share={share} color={typeColor[t.fileType]} /></div>
              <div className="pl-4.5 text-xs text-muted-foreground">{t.files.toLocaleString()} {t.files === 1 ? 'file' : 'files'}</div>
            </li>
          );
        })}
        {usage.otherTypes && (
          <li className="flex gap-2 text-muted-foreground">
            <span className="flex-1 pl-4.5">{usage.otherTypes.items.toLocaleString()} more extensions</span>
            <span>{formatBytes(usage.otherTypes.bytes)}</span>
          </li>
        )}
      </ul>
    </section>
  );
}
