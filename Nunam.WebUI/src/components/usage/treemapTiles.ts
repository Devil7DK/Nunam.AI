import type { FileType, SearchResult, UsageEntry, UsageRest } from '@/api/nunam';

export interface TreemapTile {
  key: string;
  name: string;
  /** Shown under the name on hover: for a file in the flat view, the folder it is in. */
  detail?: string;
  /** Path segments below the shown folder, for opening a folder. */
  segments: string[];
  isFolder: boolean;
  bytes: number;
  files: number;
  fileType: FileType | null;
  fileId: string | null;
  /** Stands for what a list left out, taken together. */
  rest?: boolean;
  children?: TreemapTile[];
}

function restTile(key: string, segments: string[], rest: UsageRest, noun: 'item' | 'file'): TreemapTile {
  return {
    key, name: `${rest.items.toLocaleString()} smaller ${noun}${rest.items === 1 ? '' : 's'}`, segments,
    isFolder: false, bytes: rest.bytes, files: rest.files, fileType: null, fileId: null, rest: true,
  };
}

/** The folder's entries, each folder framed with its own largest entries inside. */
export function folderTiles(entries: UsageEntry[], rest: UsageRest | null): TreemapTile[] {
  const tiles = entries.map((e): TreemapTile => {
    const nested = e.entries?.map((n): TreemapTile => ({
      key: `${e.name}/${n.name}`, name: n.name, segments: [e.machineId ?? e.name, n.name], isFolder: n.isFolder,
      bytes: n.bytes, files: n.files, fileType: n.fileType, fileId: n.fileId,
    })) ?? [];
    if (e.rest) nested.push(restTile(`${e.name}/…`, [e.name], e.rest, 'item'));
    return {
      key: e.machineId ?? e.name, name: e.name, segments: [e.machineId ?? e.name], isFolder: e.isFolder, bytes: e.bytes, files: e.files,
      fileType: e.fileType, fileId: e.fileId, children: e.isFolder && nested.length > 0 ? nested : undefined,
    };
  });
  if (rest) tiles.push(restTile('…', [], rest, 'item'));
  return tiles;
}

/**
 * The largest files under the folder side by side, whatever folder each is in, and the rest as one
 * tile. Across machines, each file's machine is named with its folder.
 */
export function fileTiles(
  files: SearchResult[], totalBytes: number, totalFiles: number, folder: string | null, separator: string, acrossMachines: boolean,
): TreemapTile[] {
  const prefix = folder === null ? null : folder.endsWith(separator) ? folder : folder + separator;
  const tiles = files.map((f): TreemapTile => {
    const parent = f.path.slice(0, Math.max(f.path.length - f.fileName.length - 1, 0));
    const below = prefix && (parent + separator).startsWith(prefix) ? parent.slice(prefix.length) : parent;
    const detail = acrossMachines ? `${f.machine}: ${parent}` : below;
    return {
      key: f.id, name: f.fileName, detail: detail || undefined, segments: [], isFolder: false,
      bytes: f.sizeBytes ?? 0, files: 1, fileType: f.fileType, fileId: f.id,
    };
  });
  const listedBytes = tiles.reduce((sum, t) => sum + t.bytes, 0);
  const left = totalFiles - tiles.length;
  if (left > 0) tiles.push(restTile('…', [], { items: left, bytes: Math.max(totalBytes - listedBytes, 0), files: left }, 'file'));
  return tiles;
}
