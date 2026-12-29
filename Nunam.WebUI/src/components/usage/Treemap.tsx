import { useEffect, useMemo, useRef, useState } from 'react';
import { hierarchy, treemap, treemapSquarify, type HierarchyRectangularNode } from 'd3-hierarchy';
import { formatBytes } from '@/lib/format';
import type { TreemapTile as Tile } from './treemapTiles';
import { formatShare, typeColor, typeName } from './usageTypes';

const HEADER_PX = 18;

/**
 * Rectangles sized by bytes. Folders with entries inside are framed; files and folders are coloured
 * by the type taking most of their space. The tables below carry the same entries for keyboard and
 * screen readers.
 */
export function Treemap({ tiles, total, onOpenFolder, onOpenFile }: {
  tiles: Tile[];
  total: number;
  onOpenFolder: (segments: string[]) => void;
  onOpenFile: (fileId: string) => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 0, height: 0 });
  const [hover, setHover] = useState<{ tile: Tile; x: number; y: number } | null>(null);

  useEffect(() => {
    const element = box.current;
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => {
      setSize({ width: Math.floor(entry.contentRect.width), height: Math.floor(entry.contentRect.height) });
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const nodes = useMemo(() => {
    if (size.width === 0 || size.height === 0) return [];
    const root = hierarchy<Tile>(
      { key: '', name: '', segments: [], isFolder: true, bytes: total, files: 0, fileType: null, fileId: null, children: tiles },
      (t) => t.children)
      .sum((t) => (t.children ? 0 : Math.max(t.bytes, 0)))
      .sort((a, b) => (b.value ?? 0) - (a.value ?? 0));
    const layout = treemap<Tile>()
      .tile(treemapSquarify)
      .size([size.width, size.height])
      .paddingInner(2)
      .paddingTop((n) => (n.depth === 1 && n.children ? HEADER_PX : 0))
      .paddingLeft((n) => (n.depth === 1 && n.children ? 2 : 0))
      .paddingRight((n) => (n.depth === 1 && n.children ? 2 : 0))
      .paddingBottom((n) => (n.depth === 1 && n.children ? 2 : 0));
    return layout(root).descendants().filter((n) => n.depth > 0 && n.x1 - n.x0 >= 1 && n.y1 - n.y0 >= 1);
  }, [tiles, total, size]);

  const open = (tile: Tile) => {
    if (tile.rest) {
      if (tile.segments.length > 0) onOpenFolder(tile.segments);
    } else if (tile.isFolder) {
      onOpenFolder(tile.segments);
    } else if (tile.fileId) {
      onOpenFile(tile.fileId);
    }
  };

  const track = (tile: Tile, e: React.MouseEvent) => {
    const bounds = box.current?.getBoundingClientRect();
    if (bounds) setHover({ tile, x: e.clientX - bounds.left, y: e.clientY - bounds.top });
  };

  return (
    <div ref={box} className="relative h-[22rem] w-full select-none overflow-hidden rounded-md bg-background" aria-hidden onMouseLeave={() => setHover(null)}>
      {nodes.map((n: HierarchyRectangularNode<Tile>) => {
        const t = n.data;
        const width = n.x1 - n.x0;
        const height = n.y1 - n.y0;
        const frame = n.depth === 1 && !!n.children;
        const fill = t.fileType ? typeColor[t.fileType] : 'var(--muted)';
        return (
          <div
            key={t.key}
            className={`absolute cursor-pointer overflow-hidden ${frame ? 'rounded-sm border bg-muted/60 hover:border-foreground/40' : 'rounded-[3px] hover:brightness-110'}`}
            style={{
              left: n.x0, top: n.y0, width, height,
              background: frame ? undefined : t.rest
                ? 'repeating-linear-gradient(45deg, var(--muted), var(--muted) 4px, var(--border) 4px, var(--border) 6px)'
                : fill,
              opacity: !frame && t.isFolder ? 0.7 : undefined,
            }}
            onClick={(e) => { e.stopPropagation(); open(t); }}
            onMouseMove={(e) => { e.stopPropagation(); track(t, e); }}
          >
            {frame && width > 40 && (
              <div className="truncate px-1 text-[11px] leading-[18px] font-medium text-foreground">
                {t.name} <span className="text-muted-foreground">{formatBytes(t.bytes)}</span>
              </div>
            )}
            {!frame && width > 56 && height > 22 && (
              <div className="m-1 inline-block max-w-[calc(100%-0.5rem)] truncate rounded-sm bg-background/85 px-1 text-[11px] leading-4 text-foreground">
                {t.name}
              </div>
            )}
          </div>
        );
      })}
      {hover && (
        <div
          className="pointer-events-none absolute z-10 max-w-72 rounded-md border bg-popover px-2.5 py-1.5 text-xs text-popover-foreground shadow-md"
          style={{
            left: Math.min(hover.x + 12, size.width - 200),
            top: hover.y + 16 > size.height - 70 ? hover.y - 70 : hover.y + 16,
          }}
        >
          <div className="truncate font-medium">{hover.tile.name}</div>
          {hover.tile.detail && <div className="truncate text-muted-foreground">in {hover.tile.detail}</div>}
          <div className="tabular-nums text-muted-foreground">
            {formatBytes(hover.tile.bytes)}
            {total > 0 && ` · ${formatShare(hover.tile.bytes / total)}`}
            {(hover.tile.isFolder || hover.tile.rest) && ` · ${hover.tile.files.toLocaleString()} ${hover.tile.files === 1 ? 'file' : 'files'}`}
          </div>
          {hover.tile.fileType && !hover.tile.rest && (
            <div className="text-muted-foreground">
              {hover.tile.isFolder ? `Mostly ${typeName[hover.tile.fileType].toLowerCase()}` : typeName[hover.tile.fileType].replace(/s$/, '')}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
