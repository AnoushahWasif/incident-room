import { useState, type FormEvent } from 'react';
import type { Details } from '../api';
import type { Task } from '../live/story';
import { Problem, buttonClass, inputClass } from '../ui';
import { useChange, type Feed } from './useChange';

interface Props {
  incidentId: string;
  tasks: Task[];
  members: Details['members'];
  mayChange: boolean;
  nameOf: (id: unknown) => string;
  feed: Feed;
}

export function Tasks({ tasks, ...props }: Props) {
  return (
    <section aria-labelledby="tasks">
      <h2 id="tasks" className="text-xl font-semibold">
        Tasks
      </h2>
      {tasks.length === 0 ? (
        <p className="mt-4 text-slate-700">No tasks yet.</p>
      ) : (
        <ul aria-label="Tasks" className="mt-4 divide-y divide-slate-200 rounded border border-slate-300 bg-white">
          {tasks.map((task) => (
            <TaskRow key={task.id} task={task} {...props} />
          ))}
        </ul>
      )}
      {props.mayChange && <AddTaskForm {...props} />}
    </section>
  );
}

const wanted = (task: Task) => ({ title: task.title, assigneeId: task.assigneeId, done: task.done, basedOn: task.changedAt });

function TaskRow({ incidentId, task, members, mayChange, nameOf, feed }: { task: Task } & Omit<Props, 'tasks'>) {
  const { send, busy, problem } = useChange(feed);
  const [editing, setEditing] = useState<Task | null>(null);
  const path = `/incidents/${incidentId}/tasks/${task.id}`;
  if (editing !== null) {
    return (
      <li className="p-3">
        <EditTaskForm path={path} start={editing} now={task} members={members} nameOf={nameOf} feed={feed} onClose={() => setEditing(null)} />
      </li>
    );
  }
  return (
    <li className="space-y-2 p-3">
      <div className="flex items-center gap-3">
        <div className="min-w-0 flex-1">
          <label className="flex min-h-11 items-center gap-3">
            <input
              type="checkbox"
              // Shown at once, and taken back if it can't be saved.
              checked={busy ? !task.done : task.done}
              disabled={!mayChange || busy}
              onChange={() => void send(path, { ...wanted(task), done: !task.done })}
              className="size-5 shrink-0"
            />
            <span className={`min-w-0 break-words ${task.done ? 'line-through' : ''}`}>{task.title}</span>
          </label>
          <p className="ml-8 text-sm text-slate-700">{task.assigneeId === null ? 'Nobody on it' : nameOf(task.assigneeId)}</p>
        </div>
        {mayChange && (
          <button type="button" aria-label={`Edit ${task.title}`} className={buttonClass.quiet} onClick={() => setEditing(task)}>
            Edit
          </button>
        )}
      </div>
      <Problem text={problem} />
    </li>
  );
}

/** Keeps what the person typed when someone else changes the task meanwhile, and lets them choose. */
function EditTaskForm({
  path,
  start,
  now,
  members,
  nameOf,
  feed,
  onClose,
}: {
  path: string;
  start: Task;
  now: Task;
  members: Details['members'];
  nameOf: (id: unknown) => string;
  feed: Feed;
  onClose: () => void;
}) {
  const { send, changed, busy, problem } = useChange(feed);
  const [title, setTitle] = useState(start.title);
  const [assignee, setAssignee] = useState(start.assigneeId ?? '');
  const overtaken = now.changedAt > start.changedAt;

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const mine = { ...wanted(now), title: title.trim(), assigneeId: assignee === '' ? null : assignee };
    const alreadySo = mine.title === now.title && mine.assigneeId === now.assigneeId;
    // The notice below has shown what it says now, so saving over it is a decision and not an accident.
    if (alreadySo || (await send(path, mine))) {
      onClose();
    }
  }

  return (
    <form onSubmit={(e) => void onSubmit(e)} onChange={changed} className="space-y-3">
      <label className="block">
        Task
        <input value={title} onChange={(e) => setTitle(e.target.value)} required maxLength={200} className={inputClass} />
      </label>
      <AssigneeSelect value={assignee} onChange={setAssignee} members={members} />
      {overtaken && (
        <div role="alert" className="rounded border border-amber-600 bg-amber-50 p-3 text-amber-950">
          <p>{nameOf(now.changedBy)} changed this while you were editing. It now says:</p>
          <p className="mt-1 font-medium break-words">
            {now.title} · {now.assigneeId === null ? 'nobody on it' : nameOf(now.assigneeId)} · {now.done ? 'done' : 'not done'}
          </p>
        </div>
      )}
      <Problem text={problem} />
      <div className="flex flex-wrap gap-2">
        <button type="submit" disabled={busy} className={buttonClass.main}>
          {overtaken ? 'Save mine instead' : 'Save task'}
        </button>
        <button type="button" onClick={onClose} className={buttonClass.quiet}>
          {overtaken ? 'Keep theirs' : 'Cancel'}
        </button>
      </div>
    </form>
  );
}

function AddTaskForm({ incidentId, members, feed }: Omit<Props, 'tasks'>) {
  const { send, changed, busy, problem } = useChange(feed);
  const [title, setTitle] = useState('');
  const [assignee, setAssignee] = useState('');

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (await send(`/incidents/${incidentId}/tasks`, { title, assigneeId: assignee === '' ? null : assignee })) {
      setTitle('');
      setAssignee('');
    }
  }

  return (
    <form onSubmit={(e) => void onSubmit(e)} onChange={changed} className="mt-4 space-y-3">
      <label className="block">
        New task
        <input value={title} onChange={(e) => setTitle(e.target.value)} required maxLength={200} className={inputClass} />
      </label>
      <AssigneeSelect value={assignee} onChange={setAssignee} members={members} />
      <Problem text={problem} />
      <button type="submit" disabled={busy} className={buttonClass.quiet}>
        {busy ? 'Adding…' : 'Add task'}
      </button>
    </form>
  );
}

function AssigneeSelect({ value, onChange, members }: { value: string; onChange: (id: string) => void; members: Details['members'] }) {
  const able = members.filter((member) => member.role !== 'viewer');
  // Someone made a viewer keeps their tasks until they're given to someone else.
  const kept = members.find((member) => member.userId === value && member.role === 'viewer');
  return (
    <label className="block">
      Who’s on it
      <select value={value} onChange={(e) => onChange(e.target.value)} className={inputClass}>
        <option value="">Nobody</option>
        {[...able, ...(kept ? [kept] : [])].map((member) => (
          <option key={member.userId} value={member.userId}>
            {member.name}
          </option>
        ))}
      </select>
    </label>
  );
}
