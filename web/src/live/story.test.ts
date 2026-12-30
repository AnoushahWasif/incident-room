import type { IncidentEvent } from '../api';
import { tell } from './story';

const names: Record<string, string> = { u1: 'Ada', u2: 'Ben' };
const nameOf = (id: unknown) => names[String(id)] ?? 'Someone';
const timeline = (...events: [kind: string, data: IncidentEvent['data'], authorId?: string][]): IncidentEvent[] =>
  events.map(([kind, data, authorId = 'u1'], i) => ({ number: i + 1, requestId: `r${String(i)}`, authorId, kind, data, at: '2026-12-30T10:00:00Z' }));

test('each event is told in words, and the tasks end up as they are now', () => {
  const story = tell(
    timeline(
      ['incident.opened', { title: 'Leaked key', severity: 1 }],
      ['member.set', { userId: 'u2', role: 'responder' }],
      ['task.added', { taskId: 't1', title: 'Call the bank', assigneeId: 'u2' }],
      ['task.added', { taskId: 't2', title: 'Rotate keys', assigneeId: null }],
      ['task.changed', { taskId: 't1', title: 'Call both banks', assigneeId: 'u1', done: false }, 'u2'],
      ['task.changed', { taskId: 't2', title: 'Rotate keys', assigneeId: 'u2', done: true }],
      ['severity.changed', { severity: 3 }],
      ['note.added', { text: 'Quiet now' }],
    ),
    nameOf,
  );

  expect(story.texts).toEqual([
    'Opened the incident with critical severity.',
    'Made Ben responder.',
    'Added the task “Call the bank” for Ben.',
    'Added the task “Rotate keys”.',
    'Task “Call the bank”: renamed it to “Call both banks”, gave it to Ada.',
    'Task “Rotate keys”: gave it to Ben, marked it done.',
    'Changed the severity from critical to medium.',
    'Quiet now',
  ]);
  expect(story).toMatchObject({ severity: 3, severityChangedAt: 7 });
  expect(story.tasks).toEqual([
    { id: 't1', title: 'Call both banks', assigneeId: 'u1', done: false, changedAt: 5, changedBy: 'u2' },
    { id: 't2', title: 'Rotate keys', assigneeId: 'u2', done: true, changedAt: 6, changedBy: 'u1' },
  ]);
});

test('someone who is removed is taken off their tasks, which counts as a change', () => {
  const story = tell(
    timeline(
      ['incident.opened', { title: 'x', severity: 2 }],
      ['task.added', { taskId: 't1', title: 'Theirs', assigneeId: 'u2' }],
      ['task.added', { taskId: 't2', title: 'Not theirs', assigneeId: 'u1' }],
      ['member.removed', { userId: 'u2' }],
      ['member.removed', { userId: 'u3' }],
    ),
    nameOf,
  );

  expect(story.texts.slice(3)).toEqual(['Removed Ben. One open task has nobody on it now.', 'Removed Someone.']);
  expect(story.tasks.map((t) => [t.assigneeId, t.changedAt])).toEqual([
    [null, 4],
    ['u1', 3],
  ]);
});

test('an event this page doesn’t know yet doesn’t break it', () => {
  expect(tell(timeline(['incident.opened', { severity: 2 }], ['file.attached', {}]), nameOf).texts[1]).toBe('file.attached');
});
