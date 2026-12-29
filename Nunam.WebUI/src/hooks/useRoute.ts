import { useCallback, useEffect, useState } from 'react';

export type Route = { page: 'search' } | { page: 'consent' } | { page: 'ask' } | { page: 'ai' } | { page: 'people' } | { page: 'jobs'; machineId: string | null } | { page: 'usage'; machineId: string | null; path: string | null } | { page: 'machines'; machineId: string | null };

function read(): Route {
  if (/^\/ai\/?$/i.test(window.location.pathname)) return { page: 'ai' };
  if (/^\/ask\/?$/i.test(window.location.pathname)) return { page: 'ask' };
  if (/^\/oauth\/authorize\/?$/i.test(window.location.pathname)) return { page: 'consent' };
  if (/^\/people\/?$/i.test(window.location.pathname)) return { page: 'people' };
  if (/^\/usage\/?$/i.test(window.location.pathname)) {
    const query = new URLSearchParams(window.location.search);
    return { page: 'usage', machineId: query.get('machine'), path: query.get('path') };
  }
  if (/^\/jobs\/?$/i.test(window.location.pathname)) {
    return { page: 'jobs', machineId: new URLSearchParams(window.location.search).get('machine') };
  }
  const match = window.location.pathname.match(/^\/machines(?:\/([0-9a-f-]{36}))?\/?$/i);
  return match ? { page: 'machines', machineId: match[1] ?? null } : { page: 'search' };
}

/** The page shown, from the path: / for search, /ask for the assistant, /machines[/id] for the machines page, /people, /jobs[?machine=id], /usage[?machine=id&path=folder], /ai, and /oauth/authorize for an app asking to connect for the AI settings. */
export function useRoute() {
  const [route, setRoute] = useState<Route>(read);

  useEffect(() => {
    const onPop = () => setRoute(read());
    window.addEventListener('popstate', onPop);
    return () => window.removeEventListener('popstate', onPop);
  }, []);

  const navigate = useCallback((path: string) => {
    window.history.pushState(null, '', path);
    setRoute(read());
  }, []);

  return [route, navigate] as const;
}
