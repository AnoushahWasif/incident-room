import type { IncidentEvent } from '../api';

/** The live connection, as far as following an incident needs it. */
export interface LiveConnection {
  start(): Promise<void>;
  stop(): Promise<void>;
  /** The number of the newest event, or null if there is no such incident for this person. */
  join(incidentId: string): Promise<number | null>;
  onEvents(listener: (events: IncidentEvent[]) => void): void;
  onRemoved(listener: () => void): void;
  onClose(listener: () => void): void;
}

export type Status = 'connecting' | 'live' | 'reconnecting' | 'removed' | 'gone';

export interface Followed {
  status: Status;
  events: readonly IncidentEvent[];
}

interface Run {
  stopped: boolean;
  end: () => void;
}

const waits = [0, 1000, 2000, 5000, 10_000];

/**
 * Keeps one incident's timeline complete and in order. An event is added only if it has the next number. If one is
 * missing, or the connection was lost, what's missing is fetched. If that fails too, it starts over with a new
 * connection, so a gap never stays.
 */
export class Follower {
  private followed: Followed = { status: 'connecting', events: [] };
  private readonly listeners = new Set<() => void>();
  private lastJob: Promise<void> = Promise.resolve();
  private skipWait: () => void = () => undefined;
  private readonly incidentId: string;
  private readonly connect: () => LiveConnection;
  private readonly fetchAfter: (after: number) => Promise<IncidentEvent[]>;

  constructor(incidentId: string, connect: () => LiveConnection, fetchAfter: (after: number) => Promise<IncidentEvent[]>) {
    this.incidentId = incidentId;
    this.connect = connect;
    this.fetchAfter = fetchAfter;
  }

  readonly subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  readonly current = () => this.followed;

  /** Follows until the function it returns is called. */
  start(): () => void {
    const run: Run = { stopped: false, end: () => undefined };
    void this.keepConnected(run);
    return () => {
      run.stopped = true;
      run.end();
      this.skipWait();
    };
  }

  /** For when the network just came back: don't sit out the rest of a wait. */
  retryNow(): void {
    this.skipWait();
  }

  /** New events, from the live connection or from the answer to a change of one's own. Any order, repeats included. */
  receive(events: IncidentEvent[]): Promise<void> {
    return this.inTurn(async () => {
      for (const event of events) {
        if (event.number === this.last() + 1) {
          this.add([event]);
        } else if (event.number > this.last()) {
          await this.fetchUpTo(event.number);
        }
      }
    });
  }

  /** For when something says there is an event up to this number, without having it at hand. */
  catchUpTo(number: number): Promise<void> {
    return this.inTurn(() => this.fetchUpTo(number));
  }

  private async keepConnected(run: Run): Promise<void> {
    for (let failures = 0; !run.stopped; failures++) {
      const wasLive = await this.oneConnection(run);
      if (run.stopped || this.isOver()) {
        return;
      }
      if (wasLive) {
        failures = 0;
      }
      this.set({ status: 'reconnecting' });
      await this.wait(waits[Math.min(failures, waits.length - 1)] ?? 0);
    }
  }

  /** Lasts as long as the connection does. True if it got as far as being live. */
  private async oneConnection(run: Run): Promise<boolean> {
    const connection = this.connect();
    let end: () => void = () => undefined;
    const ended = new Promise<void>((resolve) => (end = resolve));
    run.end = end;
    connection.onClose(end);
    connection.onRemoved(() => {
      // They may no longer see any of it.
      this.set({ status: 'removed', events: [] });
      end();
    });
    connection.onEvents((events) => {
      this.receive(events).catch(end);
    });
    try {
      await connection.start();
      const newest = await connection.join(this.incidentId);
      if (newest === null) {
        this.set({ status: 'gone', events: [] });
        return false;
      }
      await this.inTurn(() => this.fetchUpTo(newest));
      if (run.stopped || this.isOver()) {
        return false;
      }
      this.set({ status: 'live' });
      await ended;
      return true;
    } catch {
      return false;
    } finally {
      connection.stop().catch(() => undefined);
    }
  }

  private async fetchUpTo(number: number): Promise<void> {
    // Once it's over nothing is added, so this would never get there.
    while (this.last() < number && !this.isOver()) {
      const page = await this.fetchAfter(this.last());
      if (page.length === 0 || page.some((event, i) => event.number !== this.last() + 1 + i)) {
        throw new Error('The server left out an event.');
      }
      this.add(page);
    }
  }

  /** One at a time. Two fetches at once would both add the same events. */
  private inTurn(job: () => Promise<void>): Promise<void> {
    const result = this.lastJob.then(job);
    this.lastJob = result.catch(() => undefined);
    return result;
  }

  private last(): number {
    return this.followed.events.at(-1)?.number ?? 0;
  }

  private isOver(): boolean {
    return this.followed.status === 'removed' || this.followed.status === 'gone';
  }

  private add(events: IncidentEvent[]): void {
    if (!this.isOver()) {
      this.set({ events: [...this.followed.events, ...events] });
    }
  }

  private set(change: Partial<Followed>): void {
    this.followed = { ...this.followed, ...change };
    this.listeners.forEach((listener) => listener());
  }

  private wait(ms: number): Promise<void> {
    return new Promise((resolve) => {
      const timer = setTimeout(resolve, ms);
      this.skipWait = () => {
        clearTimeout(timer);
        resolve();
      };
    });
  }
}
