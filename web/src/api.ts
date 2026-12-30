export interface Me {
  id: string;
  name: string;
}

export type Role = 'viewer' | 'responder' | 'lead';

export interface Incident {
  id: string;
  title: string;
  severity: number;
  status: 'open' | 'closed';
  lastEvent: number;
  openedAt: string;
  myRole: Role;
}

export interface Details {
  incident: Incident;
  members: { userId: string; name: string; email: string; role: Role }[];
  /** Everyone the timeline mentions, also people who are no longer on the incident. */
  people: { id: string; name: string }[];
}

export interface IncidentEvent {
  number: number;
  requestId: string;
  authorId: string;
  kind: string;
  data: { [key: string]: unknown };
  at: string;
}

export class ApiError extends Error {
  readonly status: number;
  /** When someone else changed the same thing first: the number of the event that did it. */
  readonly changedAt: number | undefined;

  constructor(status: number, message: string, changedAt?: number) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.changedAt = changedAt;
  }
}

const signedOutListeners = new Set<() => void>();

/** Runs when any request finds that the session has ended. */
export function onSignedOut(listener: () => void): () => void {
  signedOutListeners.add(listener);
  return () => signedOutListeners.delete(listener);
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`/api${path}`, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? null : JSON.stringify(body),
  });
  if (!response.ok) {
    const problem = (await response.json().catch(() => ({}))) as { title?: string; detail?: string; errors?: Record<string, string[]>; changedAt?: number };
    const isSignIn = method === 'POST' && path === '/session';
    if (response.status === 401 && !isSignIn) {
      signedOutListeners.forEach((listener) => listener());
    }
    const message = response.status === 429 ? 'That’s a lot at once. Wait a minute and try again.' : undefined;
    throw new ApiError(
      response.status,
      message ?? Object.values(problem.errors ?? {})[0]?.[0] ?? problem.detail ?? problem.title ?? `The server answered ${String(response.status)}.`,
      problem.changedAt,
    );
  }
  return (response.status === 204 ? undefined : await response.json()) as T;
}

const waits = [500, 1500, 4000];

/**
 * Sends a change, and sends it again if no clear answer comes back. The server may have saved it just before going
 * silent, so the body must carry an id that stays the same: then it's saved once however often it arrives.
 */
export async function sendChange<T>(path: string, body: object): Promise<T> {
  for (let tries = 0; ; tries++) {
    try {
      return await request<T>('POST', path, body);
    } catch (e) {
      const wait = waits[tries];
      const answered = e instanceof ApiError && e.status < 500;
      if (answered || wait === undefined) {
        throw e;
      }
      await new Promise((resolve) => setTimeout(resolve, wait));
    }
  }
}

export const signIn = (email: string, password: string) => request<Me>('POST', '/session', { email, password });
export const signOut = () => request<undefined>('DELETE', '/session');
export const fetchIncidents = () => request<Incident[]>('GET', '/incidents');
export const fetchDetails = (id: string) => request<Details>('GET', `/incidents/${id}`);
export const fetchEventsAfter = (id: string, after: number) => request<IncidentEvent[]>('GET', `/incidents/${id}/events?after=${String(after)}`);

/** Null when nobody is signed in. */
export async function fetchMe(): Promise<Me | null> {
  try {
    return await request<Me>('GET', '/session');
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) {
      return null;
    }
    throw e;
  }
}

/** What to tell the person when something went wrong. */
export const messageFor = (error: unknown) => (error instanceof ApiError ? error.message : 'Couldn’t reach the server. Check your connection and try again.');
