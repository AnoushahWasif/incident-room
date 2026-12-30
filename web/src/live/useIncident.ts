import { useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { fetchDetails, fetchEventsAfter, type Details } from '../api';
import { openConnection } from './connection';
import type { Feed } from '../pages/useChange';
import { Follower } from './follower';

/** One incident, kept up to date. Use it with a key of the incident's id, so another incident starts afresh. */
export function useIncident(id: string) {
  const [follower] = useState(() => new Follower(id, openConnection, (after) => fetchEventsAfter(id, after)));
  const { status, events } = useSyncExternalStore(follower.subscribe, follower.current);
  const [details, setDetails] = useState<Details | null>(null);

  useEffect(() => {
    const stop = follower.start();
    const retry = () => follower.retryNow();
    window.addEventListener('online', retry);
    return () => {
      window.removeEventListener('online', retry);
      stop();
    };
  }, [follower]);

  // The people and the status come from the details, so they're fetched again after an event that changes them.
  const knownUpTo = details?.incident.lastEvent ?? 0;
  const changedAt = events.findLast((e) => e.kind.startsWith('incident.') || e.kind.startsWith('member.'))?.number ?? 0;
  const stale = changedAt > knownUpTo;
  useEffect(() => {
    if (!stale) {
      return;
    }
    let ignore = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const load = () => {
      fetchDetails(id).then(
        (loaded) => {
          if (!ignore) {
            setDetails(loaded);
          }
        },
        () => {
          if (!ignore) {
            timer = setTimeout(load, 3000);
          }
        },
      );
    };
    load();
    return () => {
      ignore = true;
      clearTimeout(timer);
    };
  }, [id, stale, changedAt]);

  // If either fails, the live connection brings the event, or its next reconnect does.
  const feed = useMemo<Feed>(
    () => ({
      receive: (event) => void follower.receive([event]).catch(() => undefined),
      catchUpTo: (number) => void follower.catchUpTo(number).catch(() => undefined),
    }),
    [follower],
  );
  return { status, events, details, feed };
}
