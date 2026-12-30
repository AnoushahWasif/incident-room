import type { Details, IncidentEvent } from '../api';

export interface Call {
  method: string;
  path: string;
  body: unknown;
}

type Reply = { status: number; body?: unknown } | 'no answer';

/** Stands in for the API: "METHOD /path" after /api. Anything not listed fails the test. */
export function fakeApi(routes: Record<string, Reply | ((call: Call) => Reply)>) {
  const calls: Call[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn((url: string, init: RequestInit = {}) => {
      const call: Call = {
        method: init.method ?? 'GET',
        path: url.replace(/^\/api/, ''),
        body: typeof init.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
      };
      calls.push(call);
      const route = routes[`${call.method} ${call.path}`];
      if (route === undefined) {
        return Promise.reject(new Error(`fakeApi: no route for ${call.method} ${call.path}`));
      }
      const reply = typeof route === 'function' ? route(call) : route;
      return reply === 'no answer'
        ? Promise.reject(new TypeError('Failed to fetch'))
        : Promise.resolve(new Response(reply.status === 204 ? null : JSON.stringify(reply.body ?? {}), { status: reply.status }));
    }),
  );
  return calls;
}

export const ada = { id: 'u1', name: 'Ada' };
export const signedIn = { status: 200, body: ada };

export const opened: IncidentEvent = {
  number: 1,
  requestId: 'i1',
  authorId: 'u1',
  kind: 'incident.opened',
  data: { title: 'Leaked key', severity: 1 },
  at: '2026-12-30T10:00:00Z',
};

export const note = (number: number, text: string, requestId = `r${String(number)}`): IncidentEvent => ({
  number,
  requestId,
  authorId: 'u2',
  kind: 'note.added',
  data: { text },
  at: '2026-12-30T10:05:00Z',
});

export const details = (change: Partial<Details['incident']> = {}): Details => ({
  incident: { id: 'i1', title: 'Leaked key', severity: 1, status: 'open', lastEvent: 1, openedAt: opened.at, myRole: 'lead', ...change },
  members: [
    { userId: 'u1', name: 'Ada', email: 'ada@example.test', role: 'lead' },
    { userId: 'u2', name: 'Ben', email: 'ben@example.test', role: 'responder' },
  ],
  people: [ada, { id: 'u2', name: 'Ben' }],
});
