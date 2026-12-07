import { useCallback, useEffect, useState } from 'react';
import { backfillFaces, deleteFaces, getFaceSettings, saveFaceSettings, type FaceSettings } from '@/api/nunam';
import { Button } from '@/components/ui/button';
import { Label } from '@/components/ui/label';
import { formatDateTime } from '@/lib/format';

const REFRESH_MS = 10_000;

/** Finding faces in images and grouping them into people, for the People page and person: searches. */
export function FacesSection({ onNavigate }: { onNavigate: (path: string) => void }) {
  const [settings, setSettings] = useState<FaceSettings | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);

  const load = useCallback((signal?: AbortSignal) => {
    getFaceSettings(signal).then(setSettings).catch(() => {});
  }, []);

  const working = (settings?.queue.pending ?? 0) + (settings?.queue.processing ?? 0) > 0;
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal);
    const timer = working ? setInterval(() => load(controller.signal), REFRESH_MS) : undefined;
    return () => {
      controller.abort();
      clearInterval(timer);
    };
  }, [load, working]);

  const run = async (action: () => Promise<FaceSettings | void>, done?: string) => {
    setBusy(true);
    setMessage(null);
    try {
      const result = await action();
      if (result) setSettings(result);
      else load();
      if (done) setMessage(done);
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'That didn’t work.');
    } finally {
      setBusy(false);
      setConfirmDelete(false);
    }
  };

  const backfill = () => run(async () => {
    const { queued } = await backfillFaces();
    setMessage(queued === 0 ? 'Every image has been searched or is already queued.' : `Queued ${queued.toLocaleString()} images.`);
  });

  if (!settings) return <p className="text-sm text-muted-foreground">Loading…</p>;
  const unscanned = settings.images - settings.scanned;

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        Finds faces in image and video previews and groups the ones that look alike into people, so they can be named on the
        People page and searched with person:Name. It runs on the AI worker’s CPU with InsightFace’s buffalo_l models, which
        aren’t included: their licence allows non-commercial use only. Put <code>det_10g.onnx</code> and <code>w600k_r50.onnx</code> in
        the worker’s <code>models/faces</code> folder.
      </p>

      <div className="grid gap-4 rounded-md border p-4">
        <div className="flex items-start gap-3">
          <input
            id="faces-enabled"
            type="checkbox"
            className="mt-0.5 size-4"
            checked={settings.enabled}
            disabled={busy}
            onChange={(e) => void run(() => saveFaceSettings(e.target.checked))}
          />
          <div className="grid gap-1">
            <Label htmlFor="faces-enabled">Find faces in new images</Label>
            <p className="text-xs text-muted-foreground">
              {settings.workerError
                ? <span className="text-destructive">The AI worker can’t find faces: {settings.workerError}</span>
                : settings.workerReportedAt
                  ? `The AI worker has the models (checked ${formatDateTime(settings.workerReportedAt)}).`
                  : 'The AI worker hasn’t said yet whether it has the models.'}
            </p>
          </div>
        </div>

        <dl className="grid grid-cols-2 gap-x-4 gap-y-1 text-sm sm:grid-cols-4">
          <div><dt className="text-xs text-muted-foreground">Images searched</dt><dd>{settings.scanned.toLocaleString()} of {settings.images.toLocaleString()}</dd></div>
          <div><dt className="text-xs text-muted-foreground">Faces</dt><dd>{settings.faces.toLocaleString()}</dd></div>
          <div><dt className="text-xs text-muted-foreground">People</dt><dd>{settings.people.toLocaleString()} ({settings.named.toLocaleString()} named)</dd></div>
          <div>
            <dt className="text-xs text-muted-foreground">Queue</dt>
            <dd>
              {settings.queue.pending.toLocaleString()} waiting
              {settings.queue.failed > 0 && <span className="text-destructive"> · {settings.queue.failed.toLocaleString()} failed</span>}
            </dd>
          </div>
        </dl>
      </div>

      {message && <p className="text-sm text-muted-foreground">{message}</p>}
      <div className="flex flex-wrap gap-2">
        <Button variant="outline" size="sm" onClick={() => void backfill()} disabled={busy || !settings.enabled || unscanned === 0}
          title={settings.enabled ? undefined : 'Turn faces on first'}>
          Find faces in existing images{unscanned > 0 && ` (${unscanned.toLocaleString()})`}
        </Button>
        <Button variant="ghost" size="sm" onClick={() => onNavigate('/people')} disabled={settings.people === 0}>Open People</Button>
        <div className="flex-1" />
        {confirmDelete ? (
          <>
            <span className="self-center text-sm">Forget {settings.faces.toLocaleString()} faces and every name?</span>
            <Button variant="destructive" size="sm" disabled={busy} onClick={() => void run(deleteFaces, 'Every face and person is gone.')}>Delete them</Button>
            <Button variant="ghost" size="sm" onClick={() => setConfirmDelete(false)}>Keep</Button>
          </>
        ) : (
          <Button variant="ghost" size="sm" className="text-destructive" disabled={busy || settings.faces + settings.people === 0} onClick={() => setConfirmDelete(true)}>
            Delete all faces…
          </Button>
        )}
      </div>
    </div>
  );
}
