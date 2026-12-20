import { CircleAlert, CircleCheck } from 'lucide-react';
import type { IndexerDetails } from '@/api/nunam';
import { Button } from '@/components/ui/button';
import { formatDateTime, formatRelative } from '@/lib/format';

export function Heading({ children }: { children: React.ReactNode }) {
  return <h3 className="mb-2 text-xs font-medium tracking-wide text-muted-foreground uppercase">{children}</h3>;
}

function Fact({ label, children, title }: { label: string; children: React.ReactNode; title?: string }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="truncate" title={title}>{children}</dd>
    </div>
  );
}

function When({ at }: { at: string | null }) {
  return <span title={formatDateTime(at)}>{formatRelative(at)}</span>;
}

export function MachineOverview({ details, onNavigate }: { details: IndexerDetails; onNavigate: (path: string) => void }) {
  const status = details.status;
  const total = (match: (status: string) => boolean) =>
    details.jobs.filter((j) => match(j.status)).reduce((n, j) => n + j.count, 0);
  const waiting = total((s) => s === 'pending' || s === 'processing');
  const failed = total((s) => s === 'failed');

  return (
    <div className="space-y-6 text-sm">
      <section>
        <dl className="grid grid-cols-2 gap-x-6 gap-y-3 sm:grid-cols-3">
          <Fact label="Files">{details.fileCount.toLocaleString()}</Fact>
          <Fact label="Last indexed"><When at={details.lastIndexedAt} /></Fact>
          <Fact label="Last report">{status ? <When at={status.reportedAt} /> : 'never'}</Fact>
          {status && (
            <>
              <Fact label="Workers started"><When at={status.startedAt} /></Fact>
              <Fact label="Service started"><When at={status.processStartedAt} /></Fact>
              <Fact label="Last scan">
                {status.scanStartedAt === null ? 'not yet'
                  : status.scanFinishedAt === null ? <>running since <When at={status.scanStartedAt} /></>
                  : <>finished <When at={status.scanFinishedAt} /></>}
              </Fact>
              <Fact label="Version">{status.version}</Fact>
              <Fact label="System" title={status.operatingSystem}>{status.operatingSystem}</Fact>
              {status.serviceAccount && <Fact label="Runs as" title={status.serviceAccount}>{status.serviceAccount}</Fact>}
            </>
          )}
        </dl>
        {!status && (
          <p className="mt-3 text-muted-foreground">
            This machine's indexer hasn't reported yet. It does within a minute of starting; if it doesn't, check its log on the machine.
          </p>
        )}
      </section>

      {status && (
        <section>
          <Heading>Watch paths</Heading>
          {status.watchPaths.length === 0 ? (
            <p className="text-muted-foreground">None configured, so nothing is indexed.</p>
          ) : (
            <ul className="space-y-1">
              {status.watchPaths.map((w) => (
                <li key={w.path} className="flex items-start gap-2">
                  {w.available
                    ? <CircleCheck className="mt-0.5 size-4 shrink-0 text-emerald-600" aria-label="Available" />
                    : <CircleAlert className="mt-0.5 size-4 shrink-0 text-destructive" aria-label="Unavailable" />}
                  <div className="min-w-0">
                    <div className="font-mono text-xs break-all">{w.path}</div>
                    {w.problem && <div className="text-xs text-destructive">{w.problem}</div>}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </section>
      )}

      <section>
        <Heading>Jobs</Heading>
        <p className="flex flex-wrap items-center gap-x-3 gap-y-1">
          <span>
            {waiting === 0 ? 'Nothing waiting' : `${waiting.toLocaleString()} waiting`}
            {failed > 0 && <span className="text-destructive"> · {failed.toLocaleString()} failed</span>}
          </span>
          <Button variant="outline" size="xs" onClick={() => onNavigate(`/jobs?machine=${details.machineId}`)}>Open in Jobs</Button>
        </p>
      </section>
    </div>
  );
}
