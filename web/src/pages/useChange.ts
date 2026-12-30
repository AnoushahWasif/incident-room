import { useRef, useState } from 'react';
import { ApiError, messageFor, sendChange, type IncidentEvent } from '../api';

/** How a form hands what it learned to the timeline. */
export interface Feed {
  receive(event: IncidentEvent): void;
  /** Make sure the timeline reaches this event. */
  catchUpTo(number: number): void;
}

/** Sends a change with an id that stays the same until it goes through or the person changes what they're sending. */
export function useChange(feed: Feed) {
  const requestId = useRef<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  async function send(path: string, body: object = {}): Promise<boolean> {
    requestId.current ??= crypto.randomUUID();
    setBusy(true);
    setProblem(null);
    try {
      const event = await sendChange<IncidentEvent>(path, { ...body, requestId: requestId.current });
      requestId.current = null;
      feed.receive(event);
      return true;
    } catch (e) {
      if (e instanceof ApiError && e.changedAt !== undefined) {
        // Refused, so nothing was saved under this id and the next try is a new change.
        requestId.current = null;
        feed.catchUpTo(e.changedAt);
      }
      setProblem(messageFor(e));
      return false;
    } finally {
      setBusy(false);
    }
  }
  const changed = () => {
    requestId.current = null;
  };
  return { send, changed, busy, problem };
}
