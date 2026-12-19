import { useEffect, useRef, useState } from 'react';
import { CircleHelp, ImageIcon, Loader2, ScanSearch, Search, X } from 'lucide-react';
import { faceImageUrl, previewUrl, uploadSearchPicture, type SearchMode } from '@/api/nunam';
import { Input } from '@/components/ui/input';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { parseQuery, removeFilter } from '@/lib/searchSyntax';
import { pictureUrl, rememberPicture } from '@/lib/searchPictures';

const syntax: [string, string][] = [
  ['path:/backups/phones/', 'path contains the text'],
  ['path:*/WhatsApp/*.jpg', 'path wildcard: * any characters, ? one'],
  ['path:~IMG_20(19|20)', 'path regular expression'],
  ['name:IMG_*.jpg', 'file name; same three forms'],
  ['rating:safe', 'safe, sensitive, explicit or unrated'],
  ['type:image  ext:pdf,docx', 'file type or extensions'],
  ['machine:home-desktop', 'machine name; * allowed'],
  ['described:no  by:claude', 'with or without a description, or by model or provider'],
  ['modified:2024  modified:>2024-03-01', 'year, month or day; >, <, a..b'],
  ['size:>10mb  size:1mb..5mb', 'size; kb, mb, gb'],
  ['person:Amma', 'photos of a person named on the People page; * allowed'],
  ['like:<file id>', 'images that look like a file; or drop, paste or pick a picture'],
  ['-path:/WhatsApp/', 'a leading - excludes'],
  ['path:"My Pictures"', 'quotes for spaces'],
];

const modes: { value: SearchMode; label: string; hint: string }[] = [
  { value: 'hybrid', label: 'Hybrid', hint: 'Words and meaning together' },
  { value: 'keyword', label: 'Keywords', hint: 'Exact words; supports "phrases" and -exclusions' },
  { value: 'semantic', label: 'Meaning', hint: 'Natural language, by meaning only' },
];

interface Props {
  query: string;
  mode: SearchMode;
  onQueryChange: (q: string) => void;
  onModeChange: (mode: SearchMode) => void;
}

export function SearchBar({ query, mode, onQueryChange, onModeChange }: Props) {
  const input = useRef<HTMLInputElement>(null);
  const [help, setHelp] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [uploadError, setUploadError] = useState<string | null>(null);
  const [dragging, setDragging] = useState(false);
  const picker = useRef<HTMLInputElement>(null);
  const { filters } = parseQuery(query);

  const searchWith = async (picture: File) => {
    if (!picture.type.startsWith('image/')) {
      setUploadError('That isn’t a picture.');
      return;
    }
    setUploading(true);
    setUploadError(null);
    try {
      const { token } = await uploadSearchPicture(picture);
      rememberPicture(token, picture);
      const withoutPicture = filters.filter((f) => f.key === 'like').reduce((q, f) => removeFilter(q, f), query);
      onQueryChange(`like:${token} ${withoutPicture}`.trim());
    } catch (e) {
      setUploadError(e instanceof Error ? e.message : 'Could not search with that picture.');
    } finally {
      setUploading(false);
    }
  };

  // "/" jumps to the search box from anywhere, as on most search-centric sites.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement;
      if (event.key === '/' && !['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) {
        event.preventDefault();
        input.current?.focus();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  return (
    <div className="space-y-2">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-center">
        <div
          className={`relative flex-1 rounded-md ${dragging ? 'ring-2 ring-ring' : ''}`}
          onDragOver={(e) => {
            if (!e.dataTransfer.types.includes('Files')) return;
            e.preventDefault();
            setDragging(true);
          }}
          onDragLeave={() => setDragging(false)}
          onDrop={(e) => {
            const picture = e.dataTransfer.files[0];
            setDragging(false);
            if (!picture) return;
            e.preventDefault();
            void searchWith(picture);
          }}
        >
          <Search className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input
            ref={input}
            type="search"
            value={query}
            onChange={(e) => onQueryChange(e.target.value)}
            onPaste={(e) => {
              const picture = [...e.clipboardData.files].find((f) => f.type.startsWith('image/'));
              if (!picture) return;
              e.preventDefault();
              void searchWith(picture);
            }}
            placeholder={mode === 'semantic' ? 'Describe what you are looking for…' : 'Search files…'}
            aria-label="Search"
            autoFocus
            className="h-10 pr-24 pl-9 text-base [&::-webkit-search-cancel-button]:hidden"
          />
          <div className="absolute top-1/2 right-2 flex -translate-y-1/2 items-center gap-0.5">
            {query && (
              <button
                type="button"
                onClick={() => {
                  onQueryChange('');
                  input.current?.focus();
                }}
                className="rounded p-0.5 text-muted-foreground hover:text-foreground"
                aria-label="Clear search"
              >
                <X className="size-4" />
              </button>
            )}
            <button
              type="button"
              onClick={() => picker.current?.click()}
              disabled={uploading}
              className="rounded p-0.5 text-muted-foreground hover:text-foreground"
              aria-label="Search with a picture"
              title="Search with a picture (or drop or paste one here)"
            >
              {uploading ? <Loader2 className="size-4 animate-spin" /> : <ScanSearch className="size-4" />}
            </button>
            <input
              ref={picker}
              type="file"
              accept="image/*"
              hidden
              onChange={(e) => {
                const picture = e.target.files?.[0];
                e.target.value = '';
                if (picture) void searchWith(picture);
              }}
            />
            <button
              type="button"
              onClick={() => setHelp((v) => !v)}
              aria-expanded={help}
              className="rounded p-0.5 text-muted-foreground hover:text-foreground aria-expanded:text-foreground"
              aria-label="Search filters you can type"
              title="Search filters you can type"
            >
              <CircleHelp className="size-4" />
            </button>
          </div>
        </div>
        <ToggleGroup
          type="single"
          variant="outline"
          value={mode}
          onValueChange={(value) => value && onModeChange(value as SearchMode)}
          aria-label="Search mode"
          className="shrink-0"
        >
          {modes.map((m) => (
            <ToggleGroupItem key={m.value} value={m.value} title={m.hint} className="h-10 px-3">
              {m.label}
            </ToggleGroupItem>
          ))}
        </ToggleGroup>
      </div>
      {uploadError && <p role="alert" className="text-sm text-destructive">{uploadError}</p>}
      {filters.length > 0 && (
        <ul className="flex flex-wrap gap-1.5" aria-label="Filters in the search">
          {filters.map((f) => (
            <li key={f.raw} className="flex items-center gap-1 rounded-md border bg-muted/50 py-0.5 pr-1 pl-2 font-mono text-xs">
              <span className={f.negated ? 'text-destructive' : undefined}>{f.negated ? 'not ' : ''}{f.key}</span>
              {f.key === 'face' ? (
                <span className="flex items-center gap-1 font-sans text-muted-foreground">
                  <img src={faceImageUrl(f.value, 48)} alt="" className="size-4 rounded-sm object-cover" />
                  similar
                </span>
              ) : f.key === 'like' ? (
                <span className="flex items-center gap-1 font-sans text-muted-foreground">
                  {/^[0-9a-f-]{36}$/i.test(f.value) ? (
                    <img src={previewUrl(f.value, 48)} alt="" className="size-4 rounded-sm object-cover" />
                  ) : pictureUrl(f.value) ? (
                    <img src={pictureUrl(f.value)} alt="" className="size-4 rounded-sm object-cover" />
                  ) : (
                    <ImageIcon className="size-3.5" />
                  )}
                  looks like this
                </span>
              ) : f.key === 'person' && /^[0-9a-f-]{36}$/i.test(f.value) ? (
                <span className="font-sans text-muted-foreground">unnamed person</span>
              ) : (
                <span className="text-muted-foreground">{f.value}</span>
              )}
              <button
                type="button"
                className="rounded p-0.5 text-muted-foreground hover:text-foreground"
                aria-label={`Remove ${f.raw}`}
                onClick={() => onQueryChange(removeFilter(query, f))}
              >
                <X className="size-3" />
              </button>
            </li>
          ))}
        </ul>
      )}
      {help && (
        <div className="rounded-md border bg-background p-3 text-sm shadow-sm">
          <p className="mb-2 text-muted-foreground">
            Type filters along with your words. Different filters must all match; the same one twice matches either.
          </p>
          <dl className="grid gap-x-4 gap-y-1 sm:grid-cols-[auto_1fr]">
            {syntax.map(([example, meaning]) => (
              <div key={example} className="contents">
                <dt>
                  <button type="button" className="font-mono text-xs hover:underline" onClick={() => onQueryChange(`${query} ${example.split('  ')[0]}`.trim())}>
                    {example}
                  </button>
                </dt>
                <dd className="text-xs text-muted-foreground">{meaning}</dd>
              </div>
            ))}
          </dl>
        </div>
      )}
    </div>
  );
}
