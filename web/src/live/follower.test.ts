import type { IncidentEvent } from '../api';
import { Follower, type LiveConnection } from './follower';

const event = (number: number): IncidentEvent => ({
  number,
  requestId: `r${String(number)}`,
  authorId: 'u1',
  kind: 'note.added',
  data: { text: `note ${String(number)}` },
  at: '2026-12-30T10:00:00Z',
});

/** A server with a timeline, and connections the test can cut or make lose messages. */
function fakeServer(saved: number) {
  const server = {
    timeline: Array.from({ length: saved }, (_, i) => event(i + 1)),
    connections: [] as { push(...numbers: number[]): void; cut(): void; remove(): void; stopped: boolean }[],
    refuse: false,
    unknown: false,
    fetchFails: 0,
    fetches: [] as number[],
    save() {
      const added = event(server.timeline.length + 1);
      server.timeline.push(added);
      return added;
    },
    connect(): LiveConnection {
      let onEvents: (events: IncidentEvent[]) => void = () => undefined;
      let onRemoved: () => void = () => undefined;
      let onClose: () => void = () => undefined;
      const connection = {
        push: (...numbers: number[]) => onEvents(numbers.map(event)),
        cut: () => onClose(),
        remove: () => onRemoved(),
        stopped: false,
      };
      return {
        start: () => {
          if (server.refuse) {
            return Promise.reject(new Error('refused'));
          }
          server.connections.push(connection);
          return Promise.resolve();
        },
        stop: () => {
          connection.stopped = true;
          return Promise.resolve();
        },
        join: () => Promise.resolve(server.unknown ? null : server.timeline.length),
        onEvents: (listener) => (onEvents = listener),
        onRemoved: (listener) => (onRemoved = listener),
        onClose: (listener) => (onClose = listener),
      };
    },
    fetchAfter(after: number): Promise<IncidentEvent[]> {
      server.fetches.push(after);
      if (server.fetchFails > 0) {
        server.fetchFails--;
        return Promise.reject(new Error('offline'));
      }
      // Two at a time, like a long timeline that comes in pages.
      return Promise.resolve(server.timeline.slice(after, after + 2));
    },
    now: () => {
      const connection = server.connections.at(-1);
      if (connection === undefined) {
        throw new Error('Nobody is connected.');
      }
      return connection;
    },
  };
  return server;
}

function follow(server: ReturnType<typeof fakeServer>) {
  const follower = new Follower('i1', () => server.connect(), (after) => server.fetchAfter(after));
  const stop = follower.start();
  return { follower, stop, numbers: () => follower.current().events.map((e) => e.number), status: () => follower.current().status };
}

const settle = () => vi.advanceTimersByTimeAsync(0);
const upTo = (n: number) => Array.from({ length: n }, (_, i) => i + 1);

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  vi.useRealTimers();
});

test('fetches what there is, page by page, and then goes live', async () => {
  const server = fakeServer(5);
  const { numbers, status } = follow(server);
  expect(status()).toBe('connecting');
  await settle();

  expect(status()).toBe('live');
  expect(numbers()).toEqual(upTo(5));
  server.save();
  server.now().push(6);
  await settle();
  expect(numbers()).toEqual(upTo(6));
  expect(server.fetches).toEqual([0, 2, 4]);
});

test('a missing number is fetched, and repeats and late ones are ignored', async () => {
  const server = fakeServer(1);
  const { numbers } = follow(server);
  await settle();
  server.save();
  server.save();
  server.save();

  server.now().push(4);
  server.now().push(2, 3);
  server.now().push(4);
  await settle();

  expect(numbers()).toEqual(upTo(4));
});

test('events that arrive while the first ones are still being fetched are not lost', async () => {
  const server = fakeServer(3);
  const { numbers } = follow(server);
  await Promise.resolve();
  server.save();
  server.now().push(4);
  await settle();

  expect(numbers()).toEqual(upTo(4));
});

test('after a lost connection it says so, reconnects and catches up', async () => {
  const server = fakeServer(2);
  const { numbers, status } = follow(server);
  await settle();
  server.refuse = true;
  server.now().cut();
  await settle();
  expect(status()).toBe('reconnecting');
  expect(numbers()).toEqual(upTo(2));

  server.save();
  server.save();
  await vi.advanceTimersByTimeAsync(20_000);
  expect(status()).toBe('reconnecting');
  server.refuse = false;
  await vi.advanceTimersByTimeAsync(10_000);

  expect(status()).toBe('live');
  expect(numbers()).toEqual(upTo(4));
  expect(server.connections[0]?.stopped).toBe(true);
});

test('when the network comes back it doesn’t sit out the wait', async () => {
  const server = fakeServer(1);
  const { follower, status } = follow(server);
  await settle();
  server.refuse = true;
  server.now().cut();
  await vi.advanceTimersByTimeAsync(8500);
  server.refuse = false;
  expect(status()).toBe('reconnecting');

  follower.retryNow();
  await settle();

  expect(status()).toBe('live');
});

test('a gap that can’t be fetched starts over instead of staying', async () => {
  const server = fakeServer(1);
  const { numbers, status } = follow(server);
  await settle();
  server.save();
  server.save();
  server.fetchFails = 1;

  server.now().push(3);
  await vi.advanceTimersByTimeAsync(3000);

  expect(server.connections).toHaveLength(2);
  expect(status()).toBe('live');
  expect(numbers()).toEqual(upTo(3));
});

test('someone removed sees nothing more and it doesn’t reconnect', async () => {
  const server = fakeServer(3);
  const { numbers, status } = follow(server);
  await settle();

  server.now().remove();
  server.now().push(4);
  await vi.advanceTimersByTimeAsync(60_000);

  expect(status()).toBe('removed');
  expect(numbers()).toEqual([]);
  expect(server.connections).toHaveLength(1);
});

test('an unknown incident is said so, once', async () => {
  const server = fakeServer(0);
  server.unknown = true;
  const { status } = follow(server);
  await vi.advanceTimersByTimeAsync(60_000);

  expect(status()).toBe('gone');
  expect(server.connections).toHaveLength(1);
});

test('stopping closes the connection, and starting again works', async () => {
  const server = fakeServer(2);
  const { follower, stop, numbers, status } = follow(server);
  await settle();
  stop();
  await vi.advanceTimersByTimeAsync(60_000);
  expect(server.connections).toHaveLength(1);
  expect(server.connections[0]?.stopped).toBe(true);

  server.save();
  follower.start();
  await settle();

  expect(status()).toBe('live');
  expect(numbers()).toEqual(upTo(3));
});

test('whatever gets lost, repeated or cut, it ends complete and in order', async () => {
  // The same "random" run every time, so a failure can be looked at again.
  let seed = 7;
  const chance = (p: number) => {
    seed = (seed * 48271) % 2147483647;
    return seed / 2147483647 < p;
  };
  const server = fakeServer(1);
  const { numbers, status } = follow(server);
  await settle();
  for (let i = 0; i < 500; i++) {
    const { number } = server.save();
    if (!chance(0.3)) {
      server.now().push(number);
    }
    if (chance(0.2)) {
      server.now().push(Math.max(1, number - 2));
    }
    if (chance(0.05)) {
      server.fetchFails = 1;
    }
    if (chance(0.05)) {
      server.now().cut();
    }
    await vi.advanceTimersByTimeAsync(chance(0.5) ? 0 : 700);
  }
  await vi.advanceTimersByTimeAsync(30_000);
  server.save();
  server.now().push(server.timeline.length);
  await vi.advanceTimersByTimeAsync(30_000);

  expect(status()).toBe('live');
  expect(numbers()).toEqual(upTo(server.timeline.length));
});
