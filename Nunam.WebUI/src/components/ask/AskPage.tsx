import { useCallback, useEffect, useRef, useState } from 'react';
import { ArrowUp, FileText, Loader2, Plus, Search, Trash2 } from 'lucide-react';
import {
  askAssistant,
  deleteAllConversations,
  deleteConversation,
  getAssistant,
  getConversation,
  listConversations,
  saveAssistantPreferences,
  type AssistantFile,
  type AssistantInfo,
  type AssistantTurn,
  type ConversationSummary,
  type SearchResult,
} from '@/api/nunam';
import { PreviewModal } from '@/components/PreviewModal';
import { ResultCard } from '@/components/ResultCard';
import { Button } from '@/components/ui/button';
import { useExplicitImages } from '@/lib/explicitImages';
import { formatRelative } from '@/lib/format';

interface Message {
  role: 'user' | 'assistant';
  text: string;
  /** Searches run and files read, in order; a read has no total. */
  searches: { query: string; total: number | null; read?: boolean }[];
  files: AssistantFile[];
  error?: boolean;
}

const EXAMPLES = ['Where are my bills?', 'Find the land documents', 'Photos from the beach last year', 'My passport scan'];

/** Asking for files in plain words: the assistant searches, then names the files that fit. */
export function AskPage({ onSearch, isAdmin }: { onSearch: (query: string) => void; isAdmin: boolean }) {
  const [info, setInfo] = useState<AssistantInfo | null>(null);
  const [conversations, setConversations] = useState<ConversationSummary[]>([]);
  const [conversationId, setConversationId] = useState<string | null>(null);
  const [messages, setMessages] = useState<Message[]>([]);
  const [draft, setDraft] = useState('');
  const [asking, setAsking] = useState(false);
  const [open, setOpen] = useState<SearchResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmDeleteAll, setConfirmDeleteAll] = useState(false);
  const explicitImages = useExplicitImages();
  const abort = useRef<AbortController | null>(null);
  const bottom = useRef<HTMLDivElement | null>(null);

  const loadConversations = useCallback(() => {
    listConversations().then(setConversations).catch(() => {});
  }, []);

  useEffect(() => {
    getAssistant().then(setInfo, (e: Error) => setError(e.message));
    loadConversations();
    return () => abort.current?.abort();
  }, [loadConversations]);

  useEffect(() => {
    bottom.current?.scrollIntoView({ block: 'end', behavior: 'smooth' });
  }, [messages]);

  const startNew = () => {
    abort.current?.abort();
    setConversationId(null);
    setMessages([]);
    setAsking(false);
    setError(null);
  };

  const openConversation = async (id: string) => {
    abort.current?.abort();
    setError(null);
    try {
      const c = await getConversation(id);
      setConversationId(c.id);
      setMessages(c.messages.map((m) => ({
        role: m.role,
        text: m.text,
        searches: m.searches.map((query) => ({ query, total: null })),
        files: m.files,
      })));
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That conversation couldn’t be opened.');
    }
  };

  const ask = async (question: string) => {
    const text = question.trim();
    if (!text || asking) return;
    // Unsaved conversations travel with each question; a saved one is read back on the server.
    const history: AssistantTurn[] = messages.filter((m) => !m.error).map((m) => ({
      role: m.role,
      text: m.files.length > 0 ? `${m.text}\nShown: ${m.files.map((f) => f.file.fileName).join(', ')}` : m.text,
    }));
    setDraft('');
    setError(null);
    setAsking(true);
    setMessages((list) => [...list, { role: 'user', text, searches: [], files: [] }, { role: 'assistant', text: '', searches: [], files: [] }]);
    const update = (change: (m: Message) => Message) =>
      setMessages((list) => [...list.slice(0, -1), change(list[list.length - 1])]);

    const controller = new AbortController();
    abort.current = controller;
    try {
      for await (const e of askAssistant(
        { question: text, history: conversationId ? undefined : history, conversationId, safeSearch: explicitImages === 'hide' },
        controller.signal,
      )) {
        if (e.type === 'search') update((m) => ({ ...m, searches: [...m.searches, { query: e.query, total: e.total }] }));
        else if (e.type === 'read') update((m) => ({ ...m, searches: [...m.searches, { query: e.query, total: null, read: true }] }));
        else if (e.type === 'answer') update((m) => ({ ...m, text: e.message, files: e.files }));
        else if (e.type === 'error') update((m) => ({ ...m, text: e.message, error: true }));
        else if (e.type === 'saved') {
          setConversationId(e.conversationId);
          loadConversations();
        }
      }
    } catch (e) {
      if (!controller.signal.aborted) update((m) => ({ ...m, text: e instanceof Error ? e.message : 'The assistant didn’t answer.', error: true }));
    } finally {
      if (abort.current === controller) setAsking(false);
    }
  };

  const setKeep = async (keep: boolean) => {
    try {
      setInfo(await saveAssistantPreferences(keep));
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That didn’t save.');
    }
  };

  const remove = async (id: string) => {
    await deleteConversation(id).catch(() => {});
    if (id === conversationId) startNew();
    loadConversations();
  };

  const removeAll = async () => {
    await deleteAllConversations().catch(() => {});
    setConfirmDeleteAll(false);
    startNew();
    loadConversations();
  };

  if (info && !info.available) {
    return (
      <main className="mx-auto max-w-3xl px-4 py-10 text-sm text-muted-foreground">
        The assistant is turned off. {isAdmin ? 'Turn it on under AI → Assistant.' : 'An admin can turn it on.'}
      </main>
    );
  }

  const sidebar = (
    <div className="space-y-4 text-sm">
      <Button variant="outline" size="sm" className="w-full justify-start" onClick={startNew}><Plus />New conversation</Button>
      {conversations.length > 0 && (
        <ul className="space-y-0.5">
          {conversations.map((c) => (
            <li key={c.id} className={`group flex items-center gap-1 rounded-md ${c.id === conversationId ? 'bg-muted' : 'hover:bg-muted/60'}`}>
              <button type="button" className="min-w-0 flex-1 px-2 py-1.5 text-left" onClick={() => void openConversation(c.id)}>
                <span className="block truncate">{c.title}</span>
                <span className="block text-xs text-muted-foreground">{formatRelative(c.updatedAt)}</span>
              </button>
              <Button variant="ghost" size="icon-sm" className="opacity-0 group-hover:opacity-100 focus-visible:opacity-100"
                aria-label={`Delete ${c.title}`} onClick={() => void remove(c.id)}>
                <Trash2 />
              </Button>
            </li>
          ))}
        </ul>
      )}
      <div className="space-y-1 border-t pt-3">
        <label className="flex items-center gap-2">
          <input type="checkbox" className="size-4" checked={info?.keepHistory ?? false} disabled={!info} onChange={(e) => void setKeep(e.target.checked)} />
          Keep my conversations
        </label>
        <p className="text-xs text-muted-foreground">
          {info?.keepHistory
            ? 'Questions and answers are saved on the server, for you only.'
            : 'Off: a conversation is gone when you leave the page. Nothing is saved.'}
        </p>
        {conversations.length > 0 && (confirmDeleteAll ? (
          <div className="flex items-center gap-2 pt-1">
            <Button variant="destructive" size="xs" onClick={() => void removeAll()}>Delete {conversations.length}</Button>
            <Button variant="ghost" size="xs" onClick={() => setConfirmDeleteAll(false)}>Keep</Button>
          </div>
        ) : (
          <Button variant="ghost" size="xs" className="text-destructive" onClick={() => setConfirmDeleteAll(true)}>Delete saved conversations…</Button>
        ))}
      </div>
    </div>
  );

  return (
    <div className="mx-auto grid max-w-6xl gap-6 px-4 py-4 md:grid-cols-[15rem_1fr]">
      <aside className="hidden md:block">{sidebar}</aside>
      <details className="md:hidden">
        <summary className="cursor-pointer text-sm text-muted-foreground">Conversations</summary>
        <div className="pt-3">{sidebar}</div>
      </details>

      <main className="flex min-h-[calc(100svh-8rem)] min-w-0 flex-col">
        {error && <p role="alert" className="mb-3 text-sm text-destructive">{error}</p>}

        {messages.length === 0 ? (
          <div className="flex flex-1 flex-col justify-center py-10">
            <h1 className="text-lg font-semibold">Ask for a file</h1>
            <p className="mt-1 max-w-xl text-sm text-muted-foreground">
              Describe what you’re looking for the way you’d tell someone. The assistant searches your files, a few ways if
              it has to, and shows the ones that fit. {info && <>It uses <span className="font-mono text-xs">{info.model}</span>.</>}
            </p>
            <div className="mt-4 flex flex-wrap gap-2">
              {EXAMPLES.map((q) => <Button key={q} variant="outline" size="sm" onClick={() => void ask(q)}>{q}</Button>)}
            </div>
          </div>
        ) : (
          <ol className="flex-1 space-y-6 pb-4">
            {messages.map((m, i) => m.role === 'user' ? (
              <li key={i} className="ml-auto w-fit max-w-[85%] rounded-lg bg-muted px-3 py-2 text-sm whitespace-pre-wrap">{m.text}</li>
            ) : (
              <li key={i} className="space-y-2">
                {m.searches.length > 0 && (
                  <ul className="space-y-0.5 text-xs text-muted-foreground">
                    {m.searches.map((s, j) => (
                      <li key={j} className="flex items-center gap-1.5">
                        {s.read ? (
                          <><FileText className="size-3 shrink-0" /><span className="truncate">Read {s.query}</span></>
                        ) : (<>
                        <Search className="size-3 shrink-0" />
                        <button type="button" className="truncate text-left hover:underline" title="Open this search" onClick={() => onSearch(s.query)}>
                          {s.query}
                        </button>
                        {s.total !== null && <span className="shrink-0">· {s.total.toLocaleString()} found</span>}
                        </>)}
                      </li>
                    ))}
                  </ul>
                )}
                {m.text ? (
                  <p className={`text-sm ${m.error ? 'text-destructive' : ''}`}>{m.text}</p>
                ) : (
                  <p className="flex items-center gap-2 text-sm text-muted-foreground"><Loader2 className="size-4 animate-spin" />Searching…</p>
                )}
                {m.files.length > 0 && (
                  <ul className="rounded-md border">
                    {m.files
                      .filter((f) => !(explicitImages === 'hide' && f.file.safety === 'explicit'))
                      .map((f) => <ResultCard key={f.file.id} result={f.file} note={f.reason} onOpen={setOpen} />)}
                  </ul>
                )}
              </li>
            ))}
          </ol>
        )}
        <div ref={bottom} />

        <form
          className="sticky bottom-0 flex items-end gap-2 border-t bg-background py-3"
          onSubmit={(e) => { e.preventDefault(); void ask(draft); }}
        >
          <textarea
            rows={2}
            value={draft}
            maxLength={2000}
            onChange={(e) => setDraft(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
                e.preventDefault();
                void ask(draft);
              }
            }}
            placeholder={messages.length === 0 ? 'What are you looking for?' : 'Ask a follow-up, such as “only the ones from 2023”'}
            aria-label="Question"
            className="min-h-10 flex-1 resize-none rounded-md border bg-transparent px-3 py-2 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50"
          />
          <Button type="submit" size="icon" disabled={asking || !draft.trim()} aria-label="Ask">
            {asking ? <Loader2 className="animate-spin" /> : <ArrowUp />}
          </Button>
        </form>
      </main>

      <PreviewModal result={open} onClose={() => setOpen(null)} onSearch={(q) => { setOpen(null); onSearch(q); }} />
    </div>
  );
}
