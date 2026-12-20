import { useCallback, useEffect, useState } from 'react';
import { ArrowLeft, MoreHorizontal } from 'lucide-react';
import { getJobs, runJobAction, type JobAction, type JobKind, type JobStage, type JobsOverview } from '@/api/nunam';
import { CopyPathButton } from '@/components/CopyPathButton';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { formatDateTime, formatDuration, formatRate, formatRelative } from '@/lib/format';

const BUSY_REFRESH_MS = 5_000;
const IDLE_REFRESH_MS = 15_000;

const selectClass =
  'h-8 rounded-md border bg-transparent px-2 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50';

interface StageText {
  name: string;
  what: string;
  /** What a covered file is, after "N of M". */
  covered: string;
  /** What the stage works on, for counts in the menu and confirmations. */
  noun: string;
  /** What redoing every file costs or changes, beyond the time it takes. */
  redoNote: string;
  /** What emptying the queue leaves undone. */
  clearNote: string;
}

const stageText: Record<JobKind, StageText> = {
  parse: {
    name: 'Read files',
    what: 'Each machine’s indexer reads the text, details and preview of its files.',
    covered: 'read in full',
    noun: 'files',
    redoNote: 'Each indexer reads its files again. Files that haven’t changed aren’t sent to the AI worker again.',
    clearNote: 'Changed files that were waiting stay as they were indexed until they change again or a rescan finds them.',
  },
  classify: {
    name: 'Rate images',
    what: 'The safety check rates each preview safe, sensitive or explicit before limited describe providers see it.',
    covered: 'rated',
    noun: 'images',
    redoNote: 'Every image is rated again with the safety check as it is set now; new ratings replace the old ones.',
    clearNote: 'Images waiting to be rated before they are described won’t be described either.',
  },
  describe: {
    name: 'Describe',
    what: 'A vision model writes a short description of each image, scanned page and video frame.',
    covered: 'described',
    noun: 'images',
    redoNote: 'Every image goes to the describe providers again and its description is replaced. A cloud provider charges for each one.',
    clearNote: 'Images that were waiting keep the description they have, or stay without one.',
  },
  embed: {
    name: 'Text vectors',
    what: 'Each file’s name, text and description become a vector for search by meaning.',
    covered: 'searchable by meaning',
    noun: 'files',
    redoNote: 'Every file’s vector is made again with the embedding model.',
    clearNote: 'Files that were waiting can’t be found by meaning until they are queued again.',
  },
  imageEmbed: {
    name: 'Image search',
    what: 'Each image and video preview is read with SigLIP, for searching with a picture or by how things look.',
    covered: 'ready',
    noun: 'images',
    redoNote: 'Every image is read again on the AI worker’s CPU.',
    clearNote: 'Images that were waiting can’t be found with a picture until they are queued again.',
  },
  faces: {
    name: 'Faces',
    what: 'Finds the faces in each image and video preview and groups them into people.',
    covered: 'searched for faces',
    noun: 'images',
    redoNote: 'The faces found before in these images are replaced. Faces moved into a person by hand are grouped automatically again; names stay.',
    clearNote: 'Images that were waiting aren’t searched for faces until they are queued again.',
  },
};

type Confirm = { stage: JobStage; action: 'redo-all' | 'clear-waiting' };

/** Every stage a file goes through, how far each has got, and the actions that restart them. */
export function JobsPage({ machineId, onNavigate, isAdmin }: {
  machineId: string | null;
  onNavigate: (path: string) => void;
  isAdmin: boolean;
}) {
  const [failedKind, setFailedKind] = useState<JobKind | null>(null);
  const [data, setData] = useState<JobsOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState<Confirm | null>(null);

  const load = useCallback((signal?: AbortSignal) => {
    getJobs(machineId, failedKind, signal).then(
      (d) => { setData(d); setError(null); },
      (e: Error) => { if (e.name !== 'AbortError') setError(e.message); });
  }, [machineId, failedKind]);

  const working = data?.stages.some((s) => s.pending + s.processing > 0) ?? false;
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal);
    const timer = setInterval(() => load(controller.signal), working ? BUSY_REFRESH_MS : IDLE_REFRESH_MS);
    return () => { controller.abort(); clearInterval(timer); };
  }, [load, working]);

  const run = async (stage: JobStage, action: JobAction) => {
    setBusy(true);
    setMessage(null);
    setConfirm(null);
    try {
      const { affected, skipped } = await runJobAction(stage.kind, action, machineId);
      const name = stageText[stage.kind].name;
      const done = action === 'clear-waiting'
        ? `Removed ${affected.toLocaleString()} waiting ${name} jobs.`
        : action === 'retry-failed'
          ? `Queued ${affected.toLocaleString()} failed ${name} jobs again.`
          : affected === 0
            ? `Nothing to queue for ${name}: every one is done or already waiting.`
            : `Queued ${affected.toLocaleString()} ${name} jobs.`;
      setMessage(skipped.length > 0 ? `${done} Left out ${skipped.join(', ')}: remote management is off there.` : done);
      load();
    } catch (e) {
      setMessage(e instanceof Error ? e.message : 'That didn’t work.');
    } finally {
      setBusy(false);
    }
  };

  const machineName = machineId ? data?.machines.find((m) => m.id === machineId)?.name : null;

  return (
    <div className="mx-auto max-w-6xl px-4 py-4">
      <div className="mb-4 flex flex-wrap items-center gap-3">
        <Button variant="ghost" size="sm" onClick={() => onNavigate('/')}><ArrowLeft />Search</Button>
        <h1 className="text-base font-semibold">Jobs</h1>
        <select
          aria-label="Machine"
          className={`${selectClass} ml-auto`}
          value={machineId ?? ''}
          onChange={(e) => onNavigate(e.target.value ? `/jobs?machine=${e.target.value}` : '/jobs')}
        >
          <option value="">All machines</option>
          {data?.machines.map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
        </select>
      </div>

      {error && <p role="alert" className="mb-3 text-sm text-destructive">{error}</p>}
      {message && <p role="status" className="mb-3 text-sm text-muted-foreground">{message}</p>}
      {!data && !error && <p className="text-sm text-muted-foreground">Loading…</p>}

      {data && (
        <div className="space-y-8">
          <section className="overflow-x-auto">
            <table className="w-full min-w-[52rem] text-left text-sm tabular-nums">
              <thead className="text-xs text-muted-foreground">
                <tr className="border-b">
                  <th className="py-2 pr-4 font-medium">Stage</th>
                  <th className="w-56 py-2 pr-4 font-medium">Done so far</th>
                  <th className="py-2 pr-4 text-right font-medium">Waiting</th>
                  <th className="py-2 pr-4 text-right font-medium">Working</th>
                  <th className="py-2 pr-4 text-right font-medium">Failed</th>
                  <th className="py-2 pr-4 text-right font-medium" title="Over the last 10 minutes">Speed</th>
                  <th className="py-2 pr-4 text-right font-medium" title="At the current speed">Time left</th>
                  <th className="py-2"><span className="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {data.stages.map((stage) => (
                  <StageRow
                    key={stage.kind}
                    stage={stage}
                    busy={busy}
                    isAdmin={isAdmin}
                    onRun={(action) => action === 'redo-all' || action === 'clear-waiting'
                      ? setConfirm({ stage, action })
                      : void run(stage, action)}
                    onNavigate={onNavigate}
                  />
                ))}
              </tbody>
            </table>
            <p className="mt-2 text-xs text-muted-foreground">
              Stages run in this order for each new or changed file. AI stages wait while the AI worker or its models are
              unreachable and carry on when they are back. Finished jobs are cleared after a week.
            </p>
          </section>

          <section>
            <div className="mb-2 flex items-center gap-3">
              <h2 className="text-sm font-semibold">Recent failures</h2>
              <select
                aria-label="Stage"
                className={`${selectClass} ml-auto`}
                value={failedKind ?? ''}
                onChange={(e) => setFailedKind((e.target.value || null) as JobKind | null)}
              >
                <option value="">All stages</option>
                {data.stages.map((s) => <option key={s.kind} value={s.kind}>{stageText[s.kind].name}</option>)}
              </select>
            </div>
            {data.recentFailures.length === 0 ? (
              <p className="text-sm text-muted-foreground">None.</p>
            ) : (
              <ul className="divide-y text-sm">
                {data.recentFailures.map((f) => (
                  <li key={f.id} className="py-2">
                    <div className="flex flex-wrap items-baseline gap-x-2">
                      <span className="font-medium">{stageText[f.kind]?.name ?? f.kind}</span>
                      <span className="text-xs text-muted-foreground" title={formatDateTime(f.at)}>{f.machine} · {formatRelative(f.at)}</span>
                    </div>
                    <div className="flex items-center gap-1 font-mono text-xs text-muted-foreground">
                      <span className="truncate" title={f.path}>{f.path}</span>
                      <CopyPathButton path={f.path} />
                    </div>
                    {f.error && <p className="mt-0.5 text-xs text-destructive">{f.error}</p>}
                  </li>
                ))}
              </ul>
            )}
          </section>
        </div>
      )}

      <Dialog open={confirm !== null} onOpenChange={(open) => !open && setConfirm(null)}>
        {confirm && (
          <DialogContent>
            <DialogHeader>
              <DialogTitle>
                {confirm.action === 'redo-all'
                  ? `${stageText[confirm.stage.kind].name}: redo all?`
                  : `${stageText[confirm.stage.kind].name}: clear waiting jobs?`}
              </DialogTitle>
              <DialogDescription>
                {confirm.action === 'redo-all'
                  ? `Queues ${confirm.stage.files.toLocaleString()} ${stageText[confirm.stage.kind].noun}${machineName ? ` on ${machineName}` : ''}, including the ${confirm.stage.complete.toLocaleString()} already done. ${stageText[confirm.stage.kind].redoNote}`
                  : `Removes ${confirm.stage.pending.toLocaleString()} waiting jobs${machineName ? ` on ${machineName}` : ''}. ${stageText[confirm.stage.kind].clearNote}`}
              </DialogDescription>
            </DialogHeader>
            <DialogFooter>
              <Button variant="ghost" onClick={() => setConfirm(null)}>Cancel</Button>
              <Button
                variant={confirm.action === 'clear-waiting' ? 'destructive' : 'default'}
                disabled={busy}
                onClick={() => void run(confirm.stage, confirm.action)}
              >
                {confirm.action === 'redo-all' ? `Queue ${confirm.stage.files.toLocaleString()}` : 'Clear them'}
              </Button>
            </DialogFooter>
          </DialogContent>
        )}
      </Dialog>
    </div>
  );
}

function StageRow({ stage, busy, isAdmin, onRun, onNavigate }: {
  stage: JobStage;
  busy: boolean;
  isAdmin: boolean;
  onRun: (action: JobAction) => void;
  onNavigate: (path: string) => void;
}) {
  const text = stageText[stage.kind];
  const missing = stage.files - stage.complete;
  const remaining = stage.pending + stage.processing;
  const share = stage.files === 0 ? 0 : stage.complete / stage.files;
  const muted = 'text-muted-foreground/50';
  const number = (n: number, className = '') => (
    <td className={`py-2 pr-4 text-right align-top ${n === 0 ? muted : className}`}>{n.toLocaleString()}</td>
  );

  return (
    <tr className="border-b align-top last:border-b-0">
      <td className="max-w-80 py-2 pr-4">
        <div className="font-medium">{text.name}</div>
        <div className="text-xs text-muted-foreground">{text.what}</div>
        {stage.notice && (
          <div className="mt-0.5 text-xs text-amber-700 dark:text-amber-400">
            {stage.notice}
            {isAdmin && stage.kind !== 'parse' && stage.kind !== 'embed' && (
              <> <button type="button" className="underline underline-offset-2" onClick={() => onNavigate('/ai')}>AI settings</button></>
            )}
          </div>
        )}
      </td>
      <td className="py-2 pr-4">
        <div className="h-1.5 overflow-hidden rounded-full bg-muted" aria-hidden="true">
          <div className="h-full bg-foreground/70" style={{ width: `${Math.round(share * 1000) / 10}%` }} />
        </div>
        <div className="mt-1 text-xs text-muted-foreground">
          {stage.complete.toLocaleString()} of {stage.files.toLocaleString()} {text.covered}
        </div>
      </td>
      {number(stage.pending)}
      {number(stage.processing)}
      {number(stage.failed, 'text-destructive')}
      <td className={`py-2 pr-4 text-right ${stage.perSecond > 0 ? '' : muted}`}>{stage.perSecond > 0 ? formatRate(stage.perSecond) : '–'}</td>
      <td className={`py-2 pr-4 text-right ${remaining > 0 && stage.perSecond > 0 ? '' : muted}`}>
        {remaining === 0 ? '–' : stage.perSecond > 0 ? formatDuration(remaining / stage.perSecond) : 'waiting'}
      </td>
      <td className="py-1 text-right">
        {stage.canManage && (
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="ghost" size="icon-sm" disabled={busy} aria-label={`${text.name} actions`}><MoreHorizontal /></Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-60">
              <DropdownMenuItem disabled={missing === 0} onSelect={() => onRun('queue-missing')}>
                Queue the rest{missing > 0 && ` (${missing.toLocaleString()})`}
              </DropdownMenuItem>
              <DropdownMenuItem disabled={stage.failed === 0} onSelect={() => onRun('retry-failed')}>
                Retry failed{stage.failed > 0 && ` (${stage.failed.toLocaleString()})`}
              </DropdownMenuItem>
              <DropdownMenuSeparator />
              <DropdownMenuItem disabled={stage.files === 0} onSelect={() => onRun('redo-all')}>
                Redo all ({stage.files.toLocaleString()})…
              </DropdownMenuItem>
              <DropdownMenuItem variant="destructive" disabled={stage.pending === 0} onSelect={() => onRun('clear-waiting')}>
                Clear waiting{stage.pending > 0 && ` (${stage.pending.toLocaleString()})`}…
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>
        )}
      </td>
    </tr>
  );
}
