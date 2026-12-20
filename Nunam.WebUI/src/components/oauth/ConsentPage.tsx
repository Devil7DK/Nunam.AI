import { useEffect, useState } from 'react';
import { decideAuthorization, describeAuthorization, type AuthorizeInfo } from '@/api/nunam';
import { useAuth } from '@/auth/context';
import { Button } from '@/components/ui/button';

/**
 * The OAuth consent screen an MCP app sends the user to. The app's name is whatever it registered with, so
 * the address it returns to is shown just as plainly: that is what decides who gets the access.
 */
export function ConsentPage() {
  const { user, signOut } = useAuth();
  const search = window.location.search;
  const [info, setInfo] = useState<AuthorizeInfo | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    describeAuthorization(search, controller.signal).then(setInfo, (e: Error) => {
      if (e.name !== 'AbortError') setError(e.message);
    });
    return () => controller.abort();
  }, [search]);

  const decide = async (approve: boolean) => {
    setBusy(true);
    try {
      const { redirectTo } = await decideAuthorization(search, approve);
      window.location.assign(redirectTo);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That didn’t work.');
      setBusy(false);
    }
  };

  return (
    <main className="mx-auto flex min-h-svh max-w-md flex-col justify-center px-4 py-10">
      <p className="mb-6 text-lg font-semibold tracking-tight">Nunam</p>
      {error ? (
        <div className="space-y-2 text-sm">
          <h1 className="text-base font-semibold">This app can’t connect</h1>
          <p className="text-destructive">{error}</p>
          <p className="text-muted-foreground">Nothing was shared. Close this page and connect again from the app.</p>
        </div>
      ) : !info ? (
        <p className="text-sm text-muted-foreground">Loading…</p>
      ) : (
        <div className="space-y-5 text-sm">
          <div className="space-y-1">
            <h1 className="text-base font-semibold">Let {info.clientName} search your files?</h1>
            <p className="text-muted-foreground">
              Signed in as {user.displayName} ({user.userName}).{' '}
              <button type="button" className="underline underline-offset-2" onClick={() => void signOut()}>Not you?</button>
            </p>
          </div>

          <dl className="space-y-2 rounded-md border p-3">
            <div>
              <dt className="text-xs text-muted-foreground">Returns you to</dt>
              <dd className="font-medium break-all">{info.redirectHost}</dd>
            </div>
            <div>
              <dt className="text-xs text-muted-foreground">App name, as the app gave it</dt>
              <dd>{info.clientName}</dd>
            </div>
          </dl>

          <div className="space-y-1">
            <p>It will be able to, as you:</p>
            <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">
              <li>search the files on the machines you can see, and see their names, folders, details and snippets</li>
              <li>see the people named on the People page</li>
              {info.canReadFiles && <li>read the text of those files, which its AI model then receives</li>}
            </ul>
            <p className="text-xs text-muted-foreground">
              It can’t change anything. Disconnect it any time under your account menu → Access tokens.
            </p>
          </div>

          <p className="text-xs text-muted-foreground">Only allow apps you set up yourself. If you didn’t just connect one, choose Deny.</p>

          <div className="flex gap-2">
            <Button disabled={busy} onClick={() => void decide(true)}>Allow</Button>
            <Button variant="outline" disabled={busy} onClick={() => void decide(false)}>Deny</Button>
          </div>
        </div>
      )}
    </main>
  );
}
