import { Button } from '@/components/ui/button';

/** One stage's queue in a line, with a way to the Jobs page, where it is queued, retried or cleared. */
export function QueueSummary({ queue, done, onNavigate }: {
  queue: { pending: number; processing: number; failed: number };
  /** What the stage has finished, such as "12 of 40 images ready". */
  done?: string;
  onNavigate: (path: string) => void;
}) {
  const waiting = queue.pending + queue.processing;
  return (
    <p className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm text-muted-foreground">
      <span>
        {done && `${done} · `}
        {waiting === 0 ? 'nothing waiting' : `${waiting.toLocaleString()} waiting`}
        {queue.failed > 0 && <span className="text-destructive"> · {queue.failed.toLocaleString()} failed</span>}
      </span>
      <Button variant="outline" size="xs" onClick={() => onNavigate('/jobs')}>Open in Jobs</Button>
    </p>
  );
}
