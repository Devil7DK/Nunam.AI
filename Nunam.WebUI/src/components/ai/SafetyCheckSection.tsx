import { useState } from 'react';
import { FlaskConical } from 'lucide-react';
import {
  ApiError,
  backfillSafetyCheck,
  testSafetyCheck,
  updateSafetyCheck,
  type AIProviderKind,
  type AISettings,
  type ImageSafety,
  type SafetyCheckInput,
  type SafetyCheckMode,
  type SafetyTestResult,
} from '@/api/nunam';
import { Field } from '@/components/Field';
import { Button } from '@/components/ui/button';
import { Label } from '@/components/ui/label';
import { safetyLabels } from '@/lib/safety';

const inputClass =
  'w-full rounded-md border bg-transparent px-3 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 h-9';

/** The safety check the AI worker runs before a provider limited by rating sees an image, and how the index is rated. */
export function SafetyCheckSection({ settings, onSaved, onNavigate }: {
  settings: AISettings;
  onSaved: () => void;
  onNavigate: (path: string) => void;
}) {
  const check = settings.safetyCheck;
  const [form, setForm] = useState<SafetyCheckInput>({
    mode: check.mode, visionKind: check.visionKind, visionBaseUrl: check.visionBaseUrl, visionModel: check.visionModel,
  });
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const [test, setTest] = useState<SafetyTestResult | null>(null);
  const [queueing, setQueueing] = useState(false);

  const set = (patch: Partial<SafetyCheckInput>) => setForm((f) => ({ ...f, ...patch }));
  const fieldError = (key: string) => errors[key]?.join(' ');
  const changed = form.mode !== check.mode || form.visionKind !== check.visionKind
    || (form.visionBaseUrl ?? '') !== (check.visionBaseUrl ?? '') || (form.visionModel ?? '') !== (check.visionModel ?? '');

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setErrors({});
    setMessage(null);
    try {
      await updateSafetyCheck({ ...form, visionBaseUrl: form.visionBaseUrl?.trim() || null, visionModel: form.visionModel?.trim() || null });
      setMessage('Saved. The AI worker picks it up within 30 seconds.');
      onSaved();
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length > 0) setErrors(err.fieldErrors);
      else setMessage(err instanceof Error ? err.message : 'Could not save the safety check.');
    } finally {
      setSaving(false);
    }
  };

  const runTest = async () => {
    setTesting(true);
    setTest(null);
    setMessage(null);
    try {
      setTest(await testSafetyCheck());
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'The test failed.');
    } finally {
      setTesting(false);
    }
  };

  const backfill = async () => {
    setQueueing(true);
    setMessage(null);
    try {
      const { queued } = await backfillSafetyCheck();
      setMessage(queued === 0 ? 'Every image is rated or already queued.' : `Queued ${queued.toLocaleString()} images for rating.`);
      onSaved();
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'Could not queue the images.');
    } finally {
      setQueueing(false);
    }
  };

  const count = (safety: ImageSafety | null, source?: 'local' | 'vision') =>
    settings.safety.filter((c) => c.safety === safety && (source === undefined || c.source === source)).reduce((n, c) => n + c.files, 0);
  const limited = settings.providers.filter((p) => p.maxSafety !== null);

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        Rates an image before a provider limited to safe images sees it: explicit (nudity), sensitive (people in swimwear or
        underwear, bathing, partly dressed, or a child not fully dressed) or safe. Images rated above a provider’s limit go to
        one that may see them, or wait.
        {limited.length === 0 && ' No provider is limited yet, so nothing is checked.'}
      </p>

      <form onSubmit={save} className="grid gap-4 rounded-md border p-4">
        <div className="grid gap-4 sm:grid-cols-2">
          <div className="grid gap-1.5 content-start">
            <Label htmlFor="safety-mode">Check with</Label>
            <select id="safety-mode" className={inputClass} value={form.mode} onChange={(e) => set({ mode: e.target.value as SafetyCheckMode })}>
              <option value="vision">A vision model, and the built-in classifier when it fails</option>
              <option value="local">The built-in nudity classifier</option>
              <option value="off">Nothing: limited providers get no unrated images</option>
            </select>
            {fieldError('mode') && <p className="text-xs text-destructive">{fieldError('mode')}</p>}
            <p className="text-xs text-muted-foreground">
              The built-in classifier ({check.localModel}) runs on the worker’s CPU and only looks for nudity.
            </p>
          </div>
          {form.mode === 'vision' && (
            <div className="grid gap-1.5 content-start">
              <Label htmlFor="safety-kind">API</Label>
              <select id="safety-kind" className={inputClass} value={form.visionKind} onChange={(e) => set({ visionKind: e.target.value as AIProviderKind })}>
                <option value="ollama">Ollama</option>
                <option value="openAICompatible">OpenAI-compatible (LM Studio, vLLM)</option>
              </select>
            </div>
          )}
        </div>
        {form.mode === 'vision' && (
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Address" value={form.visionBaseUrl ?? ''} onChange={(e) => set({ visionBaseUrl: e.target.value })} error={fieldError('visionBaseUrl')}
              placeholder="http://ollama-host:11434" hint="A model on your own hardware: rating with a cloud model would send the image to the cloud first." />
            <Field label="Model" value={form.visionModel ?? ''} onChange={(e) => set({ visionModel: e.target.value })} error={fieldError('visionModel')}
              spellCheck={false} placeholder="gemma4:12b-it-qat" />
          </div>
        )}
        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" size="sm" disabled={saving || !changed}>{saving ? 'Saving…' : 'Save'}</Button>
          {check.mode === 'vision' && (
            <Button type="button" variant="outline" size="sm" onClick={runTest} disabled={testing || changed}>
              <FlaskConical />{testing ? 'Rating…' : 'Test the vision model'}
            </Button>
          )}
          {message && <p className="text-sm text-muted-foreground">{message}</p>}
        </div>
        {test && (
          <div className="rounded-md border bg-muted/40 px-3 py-2 text-sm">
            <p className="truncate font-mono text-xs text-muted-foreground" title={test.path}>{test.fileName}</p>
            {test.safety ? <p className="mt-1">Rated {safetyLabels[test.safety].toLowerCase()}</p> : <p className="mt-1 text-destructive">{test.error}</p>}
            <p className="mt-1 text-xs text-muted-foreground">{test.seconds.toFixed(1)} s · not stored</p>
          </div>
        )}
      </form>

      <table className="w-full text-sm">
        <thead>
          <tr className="border-b text-left text-xs text-muted-foreground">
            <th className="py-1.5 font-medium">Images</th>
            <th className="py-1.5 text-right font-medium">By the vision model</th>
            <th className="py-1.5 text-right font-medium">By the built-in classifier</th>
            <th className="py-1.5 text-right font-medium">Total</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {(['safe', 'sensitive', 'explicit'] as ImageSafety[]).map((s) => (
            <tr key={s} className="border-b">
              <td className="py-1.5">
                <button type="button" className="underline-offset-2 hover:underline" onClick={() => onNavigate(`/?safety=${s}&type=image`)}>{safetyLabels[s]}</button>
              </td>
              <td className="py-1.5 text-right">{count(s, 'vision').toLocaleString()}</td>
              <td className="py-1.5 text-right">{count(s, 'local').toLocaleString()}</td>
              <td className="py-1.5 text-right">{count(s).toLocaleString()}</td>
            </tr>
          ))}
          <tr>
            <td className="py-1.5 text-muted-foreground">Not rated yet</td>
            <td />
            <td />
            <td className="py-1.5 text-right">{count(null).toLocaleString()}</td>
          </tr>
        </tbody>
      </table>

      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">
          {settings.classifyQueue.pending.toLocaleString()} waiting to be rated · {settings.classifyQueue.processing.toLocaleString()} in progress
          {settings.classifyQueue.failed > 0 && ` · ${settings.classifyQueue.failed.toLocaleString()} failed`}
          . New images are rated before they are described; the ones indexed earlier go one at a time while anything waits to be described.
        </p>
        <Button
          variant="outline"
          size="sm"
          onClick={backfill}
          disabled={queueing || check.mode === 'off' || count(null) === 0}
          title={check.mode === 'off' ? 'Turn the safety check on first' : undefined}
        >
          {queueing ? 'Queueing…' : 'Rate existing images'}
        </Button>
      </div>
    </div>
  );
}
