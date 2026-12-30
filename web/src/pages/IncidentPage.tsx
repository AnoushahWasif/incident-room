import { useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { messageFor, sendChange, type Details, type IncidentEvent, type Me, type Role } from '../api';
import type { Status } from '../live/follower';
import { useIncident } from '../live/useIncident';
import { Problem, Severity, Time, buttonClass, inputClass, roles } from '../ui';

type Receive = (event: IncidentEvent) => void;

export function IncidentPage({ id, me }: { id: string; me: Me }) {
  const { status, events, details, receive } = useIncident(id);

  if (status === 'gone' || status === 'removed') {
    return (
      <div role="alert">
        <h1 className="text-2xl font-semibold">{status === 'gone' ? 'No such incident' : 'You’re no longer on this incident'}</h1>
        <p className="mt-2">
          {status === 'gone' ? 'It doesn’t exist, or you aren’t on it.' : 'You were removed, or your access changed.'}{' '}
          <Link to="/" className="underline">
            Back to your incidents
          </Link>
        </p>
      </div>
    );
  }
  return (
    <>
      {details && (
        <div className="flex flex-wrap items-center gap-3">
          <Severity level={details.incident.severity} />
          <h1 className="min-w-0 text-2xl font-semibold break-words">{details.incident.title}</h1>
          {details.incident.status === 'closed' && <span className="rounded bg-slate-700 px-2 py-0.5 text-sm font-medium text-white">Closed</span>}
        </div>
      )}
      <ConnectionStatus status={status} />
      {details && <Room details={details} events={events} me={me} receive={receive} />}
    </>
  );
}

function Room({ details, events, me, receive }: { details: Details; events: readonly IncidentEvent[]; me: Me; receive: Receive }) {
  const { incident, members } = details;
  const { id } = incident;
  const open = incident.status === 'open';
  return (
    <div className="mt-4 grid gap-8 md:grid-cols-[2fr_1fr]">
      <section aria-labelledby="timeline">
        <h2 id="timeline" className="text-xl font-semibold">
          Timeline
        </h2>
        {open && incident.myRole !== 'viewer' && <NoteForm id={id} receive={receive} />}
        <ol aria-label="Timeline, newest first" className="mt-4 space-y-3">
          {events.toReversed().map((event) => (
            <li key={event.number} className="rounded border border-slate-300 bg-white p-3">
              <p className="text-sm text-slate-700">
                #{event.number} · {nameOf(details, event.authorId)} · <Time at={event.at} />
              </p>
              <EventText event={event} details={details} />
            </li>
          ))}
        </ol>
      </section>
      <section aria-labelledby="people">
        <h2 id="people" className="text-xl font-semibold">
          People
        </h2>
        <ul aria-label="People" className="mt-4 divide-y divide-slate-200 rounded border border-slate-300 bg-white">
          {members.map((member) => (
            <li key={member.userId} className="flex flex-wrap items-center gap-2 p-3">
              <span className="min-w-0 break-words">
                {member.name}
                {member.userId === me.id && ' (you)'}
              </span>
              <span className="text-sm text-slate-700">{roles[member.role]}</span>
              {open && incident.myRole === 'lead' && member.userId !== me.id && (
                <div className="ml-auto">
                  <ChangeButton label={`Remove ${member.name}`} text="Remove" path={`/incidents/${id}/members/${member.userId}/remove`} receive={receive} />
                </div>
              )}
            </li>
          ))}
        </ul>
        {open && incident.myRole === 'lead' && (
          <>
            <AddPersonForm id={id} receive={receive} />
            <CloseIncident id={id} receive={receive} />
          </>
        )}
      </section>
    </div>
  );
}

function ConnectionStatus({ status }: { status: Status }) {
  const text = {
    connecting: 'Connecting…',
    live: 'Live: changes show up by themselves.',
    reconnecting: 'Connection lost. This page may be out of date. Reconnecting…',
  }[status as 'connecting' | 'live' | 'reconnecting'];
  return (
    <p role="status" className={`mt-2 text-sm ${status === 'reconnecting' ? 'rounded border border-amber-600 bg-amber-50 p-3 text-amber-950' : 'text-slate-700'}`}>
      {text}
    </p>
  );
}

const nameOf = (details: Details, id: unknown) => details.people.find((person) => person.id === id)?.name ?? 'Someone';

function EventText({ event, details }: { event: IncidentEvent; details: Details }) {
  switch (event.kind) {
    case 'note.added':
      return <p className="break-words whitespace-pre-wrap">{String(event.data.text)}</p>;
    case 'incident.opened':
      return <p>Opened the incident.</p>;
    case 'incident.closed':
      return <p>Closed the incident.</p>;
    case 'member.set':
      return (
        <p>
          Made {nameOf(details, event.data.userId)} {(roles[event.data.role as Role] ?? 'member').toLowerCase()}.
        </p>
      );
    case 'member.removed':
      return <p>Removed {nameOf(details, event.data.userId)}.</p>;
    default:
      return <p>{event.kind}</p>;
  }
}

/** Sends a change with an id that stays the same until it goes through or the person changes what they're sending. */
function useChange(receive: Receive) {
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
      receive(event);
      return true;
    } catch (e) {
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

function NoteForm({ id, receive }: { id: string; receive: Receive }) {
  const { send, changed, busy, problem } = useChange(receive);
  const [text, setText] = useState('');

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (await send(`/incidents/${id}/notes`, { text })) {
      setText('');
    }
  }

  return (
    <form onSubmit={(e) => void onSubmit(e)} className="mt-4 space-y-3">
      <label className="block">
        Add a note
        <textarea
          value={text}
          onChange={(e) => {
            setText(e.target.value);
            changed();
          }}
          readOnly={busy}
          required
          maxLength={4000}
          rows={3}
          className={inputClass}
        />
      </label>
      <Problem text={problem} />
      <button type="submit" disabled={busy} className={buttonClass.main}>
        {busy ? 'Adding…' : 'Add note'}
      </button>
    </form>
  );
}

function AddPersonForm({ id, receive }: { id: string; receive: Receive }) {
  const { send, changed, busy, problem } = useChange(receive);

  async function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const element = event.currentTarget;
    const form = new FormData(element);
    if (await send(`/incidents/${id}/members`, { email: String(form.get('email')), role: String(form.get('role')) })) {
      element.reset();
    }
  }

  return (
    <form onSubmit={(e) => void onSubmit(e)} onChange={changed} className="mt-6 space-y-3">
      <h3 className="font-semibold">Add someone, or change their role</h3>
      <label className="block">
        Their email
        <input name="email" type="email" required className={inputClass} />
      </label>
      <label className="block">
        Role
        <select name="role" defaultValue="responder" className={inputClass}>
          {Object.entries(roles).map(([value, name]) => (
            <option key={value} value={value}>
              {name}
            </option>
          ))}
        </select>
      </label>
      <Problem text={problem} />
      <button type="submit" disabled={busy} className={buttonClass.quiet}>
        {busy ? 'Saving…' : 'Save'}
      </button>
    </form>
  );
}

function CloseIncident({ id, receive }: { id: string; receive: Receive }) {
  const [asking, setAsking] = useState(false);
  return (
    <div className="mt-6">
      {asking ? (
        <div role="group" aria-label="Close this incident?" className="space-y-3 rounded border border-amber-600 bg-amber-50 p-3">
          <p>Nobody can add anything after that, and it can’t be opened again.</p>
          <div className="flex flex-wrap gap-2">
            <ChangeButton label="Close it" text="Close it" path={`/incidents/${id}/close`} receive={receive} />
            <button type="button" className={buttonClass.quiet} onClick={() => setAsking(false)}>
              Keep it open
            </button>
          </div>
        </div>
      ) : (
        <button type="button" className={buttonClass.quiet} onClick={() => setAsking(true)}>
          Close incident
        </button>
      )}
    </div>
  );
}

function ChangeButton({ label, text, path, receive }: { label: string; text: string; path: string; receive: Receive }) {
  const { send, busy, problem } = useChange(receive);
  return (
    <>
      <button type="button" aria-label={label} disabled={busy} onClick={() => void send(path)} className={buttonClass.quiet}>
        {text}
      </button>
      <Problem text={problem} />
    </>
  );
}
