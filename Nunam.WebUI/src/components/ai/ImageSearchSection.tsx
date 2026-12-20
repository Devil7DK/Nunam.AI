import { useCallback, useEffect, useState } from 'react';
import { getImageSearch, type ImageSearchInfo } from '@/api/nunam';
import { QueueSummary } from '@/components/jobs/QueueSummary';

const REFRESH_MS = 10_000;

/** Progress of preparing images to be found by a picture or by words. */
export function ImageSearchSection({ onNavigate }: { onNavigate: (path: string) => void }) {
  const [info, setInfo] = useState<ImageSearchInfo | null>(null);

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
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        Lets people search with a picture, open similar images from a preview, and find images by what they look like
        when searching with words. The AI worker reads each image and video preview with Google’s SigLIP model on its CPU;
        new ones are done as they are indexed.
      </p>
      {info.error && <p className="text-sm text-destructive">This server can’t read pictures or words for image search: {info.error}</p>}
      <QueueSummary
        queue={info.queue}
        done={`${info.embedded.toLocaleString()} of ${info.images.toLocaleString()} images ready`}
        onNavigate={onNavigate}
      />
    </div>
  );
}
