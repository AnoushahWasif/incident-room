import { HttpTransportType, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import type { IncidentEvent } from '../api';
import type { LiveConnection } from './follower';

/** A SignalR connection to this site. It doesn't reconnect by itself: Follower does, because it has to catch up too. */
export function openConnection(): LiveConnection {
  const hub = new HubConnectionBuilder()
    .withUrl('/live', { transport: HttpTransportType.WebSockets, skipNegotiation: true })
    .configureLogging(LogLevel.None)
    .build();
  return {
    start: () => hub.start(),
    stop: () => hub.stop(),
    join: (incidentId) => hub.invoke<number | null>('Join', incidentId),
    onEvents: (listener) => hub.on('events', (_incidentId: string, events: IncidentEvent[]) => listener(events)),
    onRemoved: (listener) => hub.on('removed', () => listener()),
    onClose: (listener) => hub.onclose(() => listener()),
  };
}
