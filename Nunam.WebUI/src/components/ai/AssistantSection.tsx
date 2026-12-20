import { useEffect, useState } from 'react';
import { FlaskConical } from 'lucide-react';
import {
  ApiError,
  getAssistantSettings,
  saveAssistantSettings,
  testAssistant,
  type AIProviderKind,
  type AssistantSettings,
} from '@/api/nunam';
import { Button } from '@/components/ui/button';
import { Label } from '@/components/ui/label';

const inputClass =
  'w-full rounded-md border bg-transparent px-3 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 h-9';

type Form = {
  enabled: boolean;
  kind: AIProviderKind;
  baseUrl: string;
  model: string;
  apiKey: string;
  removeKey: boolean;
  disableReasoning: boolean;
  askReadsFiles: boolean;
  mcpReadsFiles: boolean;
};

/** The chat model behind the Ask page. */
export function AssistantSection() {
  const [settings, setSettings] = useState<AssistantSettings | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const [test, setTest] = useState<Awaited<ReturnType<typeof testAssistant>> | null>(null);

  const adopt = (s: AssistantSettings) => {
    setSettings(s);
    setForm({
      enabled: s.enabled, kind: s.kind, baseUrl: s.baseUrl ?? '', model: s.model, apiKey: '', removeKey: false,
      disableReasoning: s.disableReasoning, askReadsFiles: s.askReadsFiles, mcpReadsFiles: s.mcpReadsFiles,
    });
  };

  useEffect(() => {
    getAssistantSettings().then(adopt).catch((e: Error) => setMessage(e.message));
  }, []);

  if (!settings || !form) return <p className="text-sm text-muted-foreground">{message ?? 'Loading…'}</p>;
  const set = (patch: Partial<Form>) => setForm({ ...form, ...patch });
  const fieldError = (key: string) => errors[key]?.join(' ');

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setErrors({});
    setMessage(null);
    try {
      adopt(await saveAssistantSettings({
        enabled: form.enabled,
        kind: form.kind,
        baseUrl: form.baseUrl.trim() || null,
        model: form.model.trim(),
        apiKey: form.removeKey ? '' : form.apiKey.trim() || null,
        disableReasoning: form.disableReasoning,
        askReadsFiles: form.askReadsFiles,
        mcpReadsFiles: form.mcpReadsFiles,
      }));
      setMessage('Saved.');
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length > 0) setErrors(err.fieldErrors);
      else setMessage(err instanceof Error ? err.message : 'Could not save.');
    } finally {
      setSaving(false);
    }
  };

  const runTest = async () => {
    setTesting(true);
    setTest(null);
    setMessage(null);
    try {
      setTest(await testAssistant());
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'The test failed.');
    } finally {
      setTesting(false);
    }
  };

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        The Ask page lets people describe a file in their own words. A chat model runs searches for them, the way they would in
        the search box, and picks the files that fit. It sees each question and the names, folders, dates and text snippets
        of the files its searches find, limited to what the person asking may see. A model on your own hardware keeps that at
        home; a cloud model receives it.
      </p>

      <form onSubmit={save} className="grid gap-4 rounded-md border p-4">
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" className="size-4" checked={form.enabled} onChange={(e) => set({ enabled: e.target.checked })} />
          Show the Ask page
        </label>

        <div className="grid gap-4 sm:grid-cols-2">
          <div className="grid gap-1.5 content-start">
            <Label htmlFor="assistant-kind">API</Label>
            <select id="assistant-kind" className={inputClass} value={form.kind} onChange={(e) => set({ kind: e.target.value as AIProviderKind })}>
              <option value="ollama">Ollama</option>
              <option value="openAICompatible">OpenAI-compatible (LM Studio, vLLM, cloud APIs)</option>
            </select>
          </div>
          <div className="grid gap-1.5 content-start">
            <Label htmlFor="assistant-model">Model</Label>
            <input id="assistant-model" className={inputClass} value={form.model} onChange={(e) => set({ model: e.target.value })} />
            {fieldError('model') && <p className="text-xs text-destructive">{fieldError('model')}</p>}
            <p className="text-xs text-muted-foreground">It has to support tool calling. The vision model already loaded for describing saves the GPU swapping models.</p>
          </div>
          <div className="grid gap-1.5 content-start">
            <Label htmlFor="assistant-url">Address</Label>
            <input id="assistant-url" className={inputClass} value={form.baseUrl} placeholder={settings.defaultBaseUrl}
              onChange={(e) => set({ baseUrl: e.target.value })} />
            {fieldError('baseUrl') && <p className="text-xs text-destructive">{fieldError('baseUrl')}</p>}
            <p className="text-xs text-muted-foreground">Empty uses the server’s own model address. For an OpenAI-compatible API, the address ends in /v1.</p>
          </div>
          <div className="grid gap-1.5 content-start">
            <Label htmlFor="assistant-key">API key</Label>
            <input id="assistant-key" type="password" autoComplete="off" className={inputClass} value={form.apiKey}
              disabled={form.removeKey || !settings.secretsConfigured}
              placeholder={settings.hasApiKey ? 'Stored; type to replace' : 'Not needed for a local model'}
              onChange={(e) => set({ apiKey: e.target.value })} />
            {fieldError('apiKey') && <p className="text-xs text-destructive">{fieldError('apiKey')}</p>}
            {!settings.secretsConfigured && <p className="text-xs text-muted-foreground">Keys can be stored once the server has NUNAM_SECRETS_KEY.</p>}
            {settings.hasApiKey && (
              <label className="flex items-center gap-2 text-xs">
                <input type="checkbox" checked={form.removeKey} onChange={(e) => set({ removeKey: e.target.checked })} />
                Remove the stored key
              </label>
            )}
          </div>
        </div>

        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" className="size-4" checked={form.disableReasoning} onChange={(e) => set({ disableReasoning: e.target.checked })} />
          Turn reasoning off (faster answers)
        </label>

        <fieldset className="grid gap-2 border-t pt-4">
          <legend className="sr-only">Reading files</legend>
          <label className="flex items-start gap-2 text-sm">
            <input type="checkbox" className="mt-0.5 size-4" checked={form.askReadsFiles} onChange={(e) => set({ askReadsFiles: e.target.checked })} />
            <span>
              Let the Ask page’s model read the text of files it finds
              <span className="block text-xs text-muted-foreground">
                So it can answer questions such as “how much was the March bill?”. Whole documents, OCR text included, go to the model above.
              </span>
            </span>
          </label>
          <label className="flex items-start gap-2 text-sm">
            <input type="checkbox" className="mt-0.5 size-4" checked={form.mcpReadsFiles} onChange={(e) => set({ mcpReadsFiles: e.target.checked })} />
            <span>
              Let MCP clients read the text of files
              <span className="block text-xs text-muted-foreground">
                Clients such as Claude Code or Open WebUI, signed in with a person’s access token, get a read_file_text tool. Their
                model, which may be a cloud one, then receives whole documents. They can search either way.
              </span>
            </span>
          </label>
          <p className="text-xs text-muted-foreground">
            MCP server: <code className="font-mono">{window.location.origin}/api/mcp</code>. Each person makes an access token from
            their account menu.
          </p>
        </fieldset>

        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" size="sm" disabled={saving}>{saving ? 'Saving…' : 'Save'}</Button>
          <Button type="button" variant="outline" size="sm" onClick={() => void runTest()} disabled={testing}>
            <FlaskConical />{testing ? 'Asking…' : 'Test: “Where are my bills?”'}
          </Button>
          {message && <span className="text-sm text-muted-foreground">{message}</span>}
        </div>
        {test && (
          <div className="space-y-1 rounded-md bg-muted/50 p-3 text-sm">
            {test.error
              ? <p className="text-destructive">{test.error}</p>
              : <p>{test.message} <span className="text-muted-foreground">({test.files} files, {test.seconds} s)</span></p>}
            {test.searches.map((q, i) => <p key={i} className="font-mono text-xs text-muted-foreground">search: {q}</p>)}
          </div>
        )}
      </form>
    </div>
  );
}
