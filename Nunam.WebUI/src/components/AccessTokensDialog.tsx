import { useCallback, useEffect, useState } from 'react';
import { Trash2 } from 'lucide-react';
import {
  createAccessToken,
  deleteAccessToken,
  disconnectApp,
  listAccessTokens,
  listConnectedApps,
  type AccessToken,
  type ConnectedApp,
} from '@/api/nunam';
import { CopyPathButton } from '@/components/CopyPathButton';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { formatDateTime, formatRelative } from '@/lib/format';

const inputClass =
  'h-9 min-w-0 flex-1 rounded-md border bg-transparent px-3 text-sm shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50';

/** Personal access tokens, which let MCP clients such as Claude Code search Nunam as this user. */
export function AccessTokensDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const [tokens, setTokens] = useState<AccessToken[] | null>(null);
  const [apps, setApps] = useState<ConnectedApp[] | null>(null);
  const [name, setName] = useState('');
  const [created, setCreated] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const endpoint = `${window.location.origin}/api/mcp`;

  const load = useCallback(() => {
    listAccessTokens().then(setTokens, (e: Error) => setError(e.message));
    listConnectedApps().then(setApps, (e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    if (open) load();
  }, [open, load]);

  // The token is shown once: closing the dialog forgets it.
  const close = (next: boolean) => {
    if (!next) {
      setCreated(null);
      setError(null);
    }
    onOpenChange(next);
  };

  const create = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const { token } = await createAccessToken(name.trim());
      setCreated(token);
      setName('');
      load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'The token wasn’t made.');
    } finally {
      setBusy(false);
    }
  };

  const remove = async (id: string) => {
    await deleteAccessToken(id).catch(() => {});
    load();
  };

  const disconnect = async (id: string) => {
    await disconnectApp(id).catch(() => {});
    load();
  };

  const claudeCode = created && `claude mcp add --transport http nunam ${endpoint} --header "Authorization: Bearer ${created}"`;

  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>Access tokens and apps</DialogTitle>
          <DialogDescription>
            A token lets an MCP client, such as Claude Code, Open WebUI or LM Studio, search your files as you, on the machines you
            can see. It works for the MCP server only, at <code className="font-mono text-xs">{endpoint}</code>, sent as an
            Authorization: Bearer header. Its model receives what its searches find.
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-4 text-sm">
          <section className="space-y-2">
            <h3 className="font-medium">Connected apps</h3>
            <p className="text-xs text-muted-foreground">
              Apps that signed in through Nunam’s own sign-in page, such as a Claude Desktop or claude.ai connector added with
              the address above. Disconnecting one stops it at once.
            </p>
            {apps && apps.length === 0 && <p className="text-muted-foreground">None.</p>}
            {apps && apps.length > 0 && (
              <ul className="divide-y rounded-md border">
                {apps.map((a) => (
                  <li key={a.id} className="flex items-center gap-3 px-3 py-2">
                    <div className="min-w-0 flex-1">
                      <div className="truncate font-medium">{a.name}</div>
                      <div className="text-xs text-muted-foreground">
                        returns to {a.redirectHost} · connected <span title={formatDateTime(a.connectedAt)}>{formatRelative(a.connectedAt)}</span>
                        {' · '}{a.lastUsedAt ? <span title={formatDateTime(a.lastUsedAt)}>used {formatRelative(a.lastUsedAt)}</span> : 'never used'}
                      </div>
                    </div>
                    <Button variant="ghost" size="xs" className="text-destructive" onClick={() => void disconnect(a.id)}>Disconnect</Button>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <h3 className="border-t pt-4 font-medium">Access tokens</h3>
          <p className="-mt-2 text-xs text-muted-foreground">For apps that take a header instead of signing in, such as Claude Code or Open WebUI.</p>
          {created ? (
            <div className="space-y-2 rounded-md border p-3">
              <p className="font-medium">Copy the token now; it isn’t shown again.</p>
              <div className="flex items-center gap-1">
                <code className="min-w-0 flex-1 truncate rounded bg-muted px-2 py-1 font-mono text-xs">{created}</code>
                <CopyPathButton path={created} />
              </div>
              <p className="text-xs text-muted-foreground">For Claude Code:</p>
              <div className="flex items-center gap-1">
                <code className="min-w-0 flex-1 truncate rounded bg-muted px-2 py-1 font-mono text-xs" title={claudeCode ?? ''}>{claudeCode}</code>
                <CopyPathButton path={claudeCode ?? ''} />
              </div>
              <Button variant="ghost" size="xs" onClick={() => setCreated(null)}>Done</Button>
            </div>
          ) : (
            <form onSubmit={create} className="flex gap-2">
              <input
                className={inputClass}
                value={name}
                maxLength={100}
                onChange={(e) => setName(e.target.value)}
                placeholder="What it’s for, such as Claude Code on my laptop"
                aria-label="Token name"
              />
              <Button type="submit" size="sm" disabled={busy || !name.trim()}>Make token</Button>
            </form>
          )}
          {error && <p role="alert" className="text-destructive">{error}</p>}

          {tokens && tokens.length === 0 && <p className="text-muted-foreground">No tokens yet.</p>}
          {tokens && tokens.length > 0 && (
            <ul className="divide-y rounded-md border">
              {tokens.map((t) => (
                <li key={t.id} className="flex items-center gap-3 px-3 py-2">
                  <div className="min-w-0 flex-1">
                    <div className="truncate font-medium">{t.name}</div>
                    <div className="text-xs text-muted-foreground">
                      <span className="font-mono">{t.prefix}…</span> · made <span title={formatDateTime(t.createdAt)}>{formatRelative(t.createdAt)}</span>
                      {' · '}{t.lastUsedAt ? <span title={formatDateTime(t.lastUsedAt)}>used {formatRelative(t.lastUsedAt)}</span> : 'never used'}
                    </div>
                  </div>
                  <Button variant="ghost" size="icon-sm" aria-label={`Delete ${t.name}`} onClick={() => void remove(t.id)}><Trash2 /></Button>
                </li>
              ))}
            </ul>
          )}
        </div>
      </DialogContent>
    </Dialog>
  );
}
