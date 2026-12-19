import { useCallback, useEffect, useState } from 'react';
import { backfillImageSearch, getImageSearch, type ImageSearchInfo } from '@/api/nunam';
import { Button } from '@/components/ui/button';

const REFRESH_MS = 10_000;

/** Progress of preparing images to be found by a picture or by words, and queuing the ones from before. */
export function ImageSearchSection() {
  const [info, setInfo] = useState<ImageSearchInfo | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback((signal?: AbortSignal) => {
    getImageSearch(signal).then(setInfo).catch(() => {});
  }, []);

  const working = (info?.queue.pending ?? 0) + (info?.queue.processing ?? 0) > 0;
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal);
    const timer = working ? setInterval(() => load(controller.signal), REFRESH_MS) : undefined;
    return () => {
      controller.abort();
      clearInterval(timer);
    };
  }, [load, working]);

  if (!info) return <p className="text-sm text-muted-foreground">Loading…</p>;
  const left = info.images - info.embedded;

  const backfill = async () => {
    setBusy(true);
    setMessage(null);
    try {
      const { queued } = await backfillImageSearch();
      setMessage(queued === 0 ? 'Every image is ready or already queued.' : `Queued ${queued.toLocaleString()} images.`);
      load();
    } catch (e) {
      setMessage(e instanceof Error ? e.message : 'That didn’t work.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        Lets people search with a picture, open similar images from a preview, and find images by what they look like
        when searching with words. The AI worker reads each image and video preview with Google’s SigLIP model on its CPU;
        new ones are done as they are indexed.
      </p>
      {info.error && <p className="text-sm text-destructive">This server can’t read pictures or words for image search: {info.error}</p>}
      <dl className="grid grid-cols-2 gap-x-4 gap-y-1 rounded-md border p-4 text-sm sm:grid-cols-3">
        <div><dt className="text-xs text-muted-foreground">Images ready</dt><dd>{info.embedded.toLocaleString()} of {info.images.toLocaleString()}</dd></div>
        <div>
          <dt className="text-xs text-muted-foreground">Queue</dt>
          <dd>
            {info.queue.pending.toLocaleString()} waiting
            {info.queue.failed > 0 && <span className="text-destructive"> · {info.queue.failed.toLocaleString()} failed</span>}
          </dd>
        </div>
      </dl>
      {message && <p className="text-sm text-muted-foreground">{message}</p>}
      <Button variant="outline" size="sm" onClick={() => void backfill()} disabled={busy || left === 0}>
        Prepare existing images{left > 0 && ` (${left.toLocaleString()})`}
      </Button>
    </div>
  );
}
