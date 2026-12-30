import type { IncidentEvent, Role } from '../api';
import { roles, severities } from '../names';

export interface Task {
  id: string;
  title: string;
  assigneeId: string | null;
  done: boolean;
  /** The number of the event that last changed it. */
  changedAt: number;
  changedBy: string;
}

export interface Story {
  tasks: Task[];
  severity: number;
  severityChangedAt: number;
  /** What each event says, in the order of the events. */
  texts: string[];
}

/**
 * Goes through the timeline from the start, keeping track of how things stood, so that each event can be put into
 * words. The tasks at the end are the tasks now. The server keeps the same tally to notice two people changing one
 * thing, so the numbers here must follow the same rules as in IncidentStore.
 */
export function tell(events: readonly IncidentEvent[], nameOf: (id: unknown) => string): Story {
  const tasks = new Map<string, Task>();
  let severity = 0;
  let severityChangedAt = 0;
  const label = (level: number) => (severities[level - 1] ?? 'unknown').toLowerCase();

  const texts = events.map(({ number, authorId, kind, data }) => {
    switch (kind) {
      case 'note.added':
        return String(data.text);
      case 'incident.opened':
        severity = Number(data.severity);
        severityChangedAt = number;
        return `Opened the incident with ${label(severity)} severity.`;
      case 'incident.closed':
        return 'Closed the incident.';
      case 'severity.changed': {
        const before = severity;
        severity = Number(data.severity);
        severityChangedAt = number;
        return `Changed the severity from ${label(before)} to ${label(severity)}.`;
      }
      case 'member.set':
        return `Made ${nameOf(data.userId)} ${(roles[data.role as Role] ?? 'member').toLowerCase()}.`;
      case 'member.removed': {
        const left = [...tasks.values()].filter((task) => task.assigneeId === data.userId);
        left.forEach((task) => tasks.set(task.id, { ...task, assigneeId: null, changedAt: number, changedBy: authorId }));
        const open = left.filter((task) => !task.done).length;
        const free = open === 0 ? '' : ` ${open === 1 ? 'One open task has' : `${String(open)} open tasks have`} nobody on it now.`;
        return `Removed ${nameOf(data.userId)}.${free}`;
      }
      case 'task.added':
      case 'task.changed': {
        const id = String(data.taskId);
        const before = tasks.get(id);
        const task: Task = {
          id,
          title: String(data.title),
          assigneeId: typeof data.assigneeId === 'string' ? data.assigneeId : null,
          done: data.done === true,
          changedAt: number,
          changedBy: authorId,
        };
        tasks.set(id, task);
        return before === undefined ? added(task, nameOf) : changed(before, task, nameOf);
      }
      default:
        // An older page may meet an event it doesn't know yet.
        return kind;
    }
  });
  return { tasks: [...tasks.values()], severity, severityChangedAt, texts };
}

const added = (task: Task, nameOf: (id: unknown) => string) =>
  `Added the task “${task.title}”${task.assigneeId === null ? '' : ` for ${nameOf(task.assigneeId)}`}.`;

function changed(before: Task, after: Task, nameOf: (id: unknown) => string): string {
  const parts = [
    before.title !== after.title && `renamed it to “${after.title}”`,
    before.assigneeId !== after.assigneeId && (after.assigneeId === null ? 'took everyone off it' : `gave it to ${nameOf(after.assigneeId)}`),
    before.done !== after.done && (after.done ? 'marked it done' : 'marked it not done'),
  ].filter((part) => part !== false);
  return `Task “${before.title}”: ${parts.join(', ')}.`;
}
