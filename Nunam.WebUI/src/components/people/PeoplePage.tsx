import { useCallback, useEffect, useState } from 'react';
import { Eye, EyeOff, MoreHorizontal, Search } from 'lucide-react';
import { ApiError, faceImageUrl, getPeople, mergePeople, updatePerson, type PersonSummary } from '@/api/nunam';
import { Blurred } from '@/components/Blurred';
import { Button } from '@/components/ui/button';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { personQuery } from '@/lib/people';

function PersonCard({ person, onSearch, onChanged }: {
  person: PersonSummary;
  onSearch: (query: string) => void;
  onChanged: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [name, setName] = useState(person.name ?? '');
  const [conflict, setConflict] = useState<PersonSummary | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const save = async () => {
    if (name.trim() === (person.name ?? '')) {
      setEditing(false);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await updatePerson(person.id, { name: name.trim() });
      setEditing(false);
      onChanged();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) setConflict(e.body as PersonSummary);
      else setError(e instanceof Error ? e.message : 'Could not save the name.');
    } finally {
      setBusy(false);
    }
  };

  const merge = async () => {
    if (!conflict) return;
    setBusy(true);
    try {
      await mergePeople(person.id, conflict.id);
      onChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not merge.');
      setBusy(false);
    }
  };

  const setHidden = async (hidden: boolean) => {
    await updatePerson(person.id, { hidden }).catch(() => {});
    onChanged();
  };

  return (
    <li className="flex flex-col gap-2">
      <Blurred explicit={person.coverExplicit} className="rounded-md border">
        <button
          type="button"
          onClick={() => onSearch(personQuery(person))}
          className="block w-full overflow-hidden rounded-md border bg-muted"
          title={`Photos of ${person.name ?? 'this person'}`}
        >
          <img src={faceImageUrl(person.coverFaceId, 256)} alt={person.name ?? 'Unnamed person'} className="aspect-square w-full object-cover" loading="lazy" />
        </button>
      </Blurred>
      {editing ? (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            void save();
          }}
          className="flex flex-col gap-1.5"
        >
          <Input
            autoFocus
            value={name}
            onChange={(e) => {
              setName(e.target.value);
              setConflict(null);
            }}
            onKeyDown={(e) => e.key === 'Escape' && setEditing(false)}
            placeholder="Name"
            maxLength={100}
            disabled={busy}
            className="h-8"
          />
          {conflict && (
            <div className="text-xs">
              <p className="text-muted-foreground">{conflict.name} is someone else already.</p>
              <Button type="button" variant="link" size="sm" className="h-auto p-0 text-xs" disabled={busy} onClick={() => void merge()}>
                Same person: merge them
              </Button>
            </div>
          )}
          {error && <p className="text-xs text-destructive">{error}</p>}
        </form>
      ) : (
        <div className="flex items-start gap-1">
          <button type="button" onClick={() => setEditing(true)} className="min-w-0 flex-1 text-left" title="Rename">
            <span className={`block truncate text-sm ${person.name ? 'font-medium' : 'text-muted-foreground'}`}>{person.name ?? 'Add a name'}</span>
            <span className="block text-xs text-muted-foreground">{person.faces.toLocaleString()} {person.faces === 1 ? 'photo' : 'photos'}</span>
          </button>
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="ghost" size="icon-sm" aria-label="More">
                <MoreHorizontal />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              <DropdownMenuItem onSelect={() => onSearch(personQuery(person))}><Search />Photos</DropdownMenuItem>
              {person.hidden
                ? <DropdownMenuItem onSelect={() => void setHidden(false)}><Eye />Show again</DropdownMenuItem>
                : <DropdownMenuItem onSelect={() => void setHidden(true)}><EyeOff />Hide</DropdownMenuItem>}
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
      )}
    </li>
  );
}

export function PeoplePage({ onSearch }: { onSearch: (query: string) => void }) {
  const [hidden, setHidden] = useState(false);
  const [people, setPeople] = useState<PersonSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback((signal?: AbortSignal) => {
    getPeople(hidden, signal)
      .then((list) => {
        setPeople(list);
        setError(null);
      })
      .catch(() => !signal?.aborted && setError('Could not load people.'));
  }, [hidden]);

  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal);
    return () => controller.abort();
  }, [load]);

  return (
    <main className="mx-auto max-w-6xl px-4 py-6">
      <div className="mb-4 flex items-baseline gap-3">
        <h2 className="text-lg font-semibold">{hidden ? 'Hidden people' : 'People'}</h2>
        <p className="flex-1 text-sm text-muted-foreground">
          {hidden ? 'People left off the list.' : 'Faces that look alike, grouped. Name someone to search for them with person:Name.'}
        </p>
        <Button variant="ghost" size="sm" onClick={() => setHidden((h) => !h)}>
          {hidden ? <Eye /> : <EyeOff />}
          {hidden ? 'Back to people' : 'Hidden'}
        </Button>
      </div>

      {error && <p className="text-sm text-destructive">{error}</p>}
      {!people && !error && (
        <ul className="grid grid-cols-[repeat(auto-fill,minmax(8.5rem,1fr))] gap-4">
          {Array.from({ length: 12 }, (_, i) => <li key={i}><Skeleton className="aspect-square w-full" /></li>)}
        </ul>
      )}
      {people?.length === 0 && (
        <p className="text-sm text-muted-foreground">
          {hidden
            ? 'No one is hidden.'
            : 'No people yet. Once an admin turns on faces on the AI page, faces are grouped as soon as the same one turns up in three photos.'}
        </p>
      )}
      {people && people.length > 0 && (
        <ul className="grid grid-cols-[repeat(auto-fill,minmax(8.5rem,1fr))] gap-4">
          {people.map((p) => <PersonCard key={`${p.id}-${p.name}`} person={p} onSearch={onSearch} onChanged={() => load()} />)}
        </ul>
      )}
    </main>
  );
}
