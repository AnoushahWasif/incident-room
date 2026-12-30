import { useMemo, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import type { Details, IncidentEvent, Me } from '../api';
import type { Status } from '../live/follower';
import { tell, type Story } from '../live/story';
import { useIncident } from '../live/useIncident';
import { roles, severities } from '../names';
import { Problem, Severity, Time, buttonClass, inputClass } from '../ui';
import { Tasks } from './Tasks';
import { useChange, type Feed } from './useChange';

export function IncidentPage({ id, me }: { id: string; me: Me }) {
  const { status, events, details, feed } = useIncident(id);
  const people = details?.people;
  const nameOf = useMemo(() => {
    const names = new Map(people?.map((person) => [person.id, person.name]));
    return (personId: unknown) => names.get(String(personId)) ?? 'Someone';
  }, [people]);
  const story = useMemo(() => tell(events, nameOf), [events, nameOf]);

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
          <Severity level={story.severity} />
          <h1 className="min-w-0 text-2xl font-semibold break-words">{details.incident.title}</h1>
          {details.incident.status === 'closed' && <span className="rounded bg-slate-700 px-2 py-0.5 text-sm font-medium text-white">Closed</span>}
        </div>
      )}
      <ConnectionStatus status={status} />
      {details && <Room details={details} events={events} story={story} nameOf={nameOf} me={me} feed={feed} />}
    </>
  );
}

function Room({
  details,
  events,
  story,
  nameOf,
  me,
  feed,
}: {
  details: Details;
  events: readonly IncidentEvent[];
  story: Story;
  nameOf: (id: unknown) => string;
  me: Me;
  feed: Feed;
}) {
  const { incident, members } = details;
  const { id } = incident;
  const open = incident.status === 'open';
  const mayChange = open && incident.myRole !== 'viewer';
  const isLead = open && incident.myRole === 'lead';
  return (
    <div className="mt-4 grid gap-8 md:grid-cols-[2fr_1fr]">
      <section aria-labelledby="timeline">
        <h2 id="timeline" className="text-xl font-semibold">
          Timeline
        </h2>
        {mayChange && <NoteForm id={id} feed={feed} />}
        <ol aria-label="Timeline, newest first" className="mt-4 space-y-3">
          {events.toReversed().map((event, i) => (
            <li key={event.number} className="rounded border border-slate-300 bg-white p-3">
              <p className="text-sm text-slate-700">
                #{event.number} · {nameOf(event.authorId)} · <Time at={event.at} />
              </p>
              <p className="break-words whitespace-pre-wrap">{story.texts[events.length - 1 - i]}</p>
            </li>
          ))}
        </ol>
      </section>
      <div className="space-y-8">
        <Tasks incidentId={id} tasks={story.tasks} members={members} mayChange={mayChange} nameOf={nameOf} feed={feed} />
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
                {isLead && member.userId !== me.id && (
                  <div className="ml-auto">
                    <ChangeButton label={`Remove ${member.name}`} text="Remove" path={`/incidents/${id}/members/${member.userId}/remove`} feed={feed} />
                  </div>
                )}
              </li>
            ))}
          </ul>
          {isLead && (
            <>
              <AddPersonForm id={id} feed={feed} />
              <SeverityForm id={id} story={story} feed={feed} />
              <CloseIncident id={id} feed={feed} />
            </>
          )}
        </section>
      </div>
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

function NoteForm({ id, feed }: { id: string; feed: Feed }) {
  const { send, changed, busy, problem } = useChange(feed);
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

function AddPersonForm({ id, feed }: { id: string; feed: Feed }) {
  const { send, changed, busy, problem } = useChange(feed);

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

function SeverityForm({ id, story, feed }: { id: string; story: Story; feed: Feed }) {
  const { send, busy, problem } = useChange(feed);
  return (
    <div className="mt-6 space-y-3">
      <label className="block">
        <span className="font-semibold">Severity</span>
        <select
          value={story.severity}
          disabled={busy}
          onChange={(e) => void send(`/incidents/${id}/severity`, { severity: Number(e.target.value), basedOn: story.severityChangedAt })}
          className={inputClass}
        >
          {severities.map((name, i) => (
            <option key={name} value={i + 1}>
              {name}
            </option>
          ))}
        </select>
      </label>
      <Problem text={problem} />
    </div>
  );
}

function CloseIncident({ id, feed }: { id: string; feed: Feed }) {
  const [asking, setAsking] = useState(false);
  return (
    <div className="mt-6">
      {asking ? (
        <div role="group" aria-label="Close this incident?" className="space-y-3 rounded border border-amber-600 bg-amber-50 p-3">
          <p>Nobody can add anything after that, and it can’t be opened again.</p>
          <div className="flex flex-wrap gap-2">
            <ChangeButton label="Close it" text="Close it" path={`/incidents/${id}/close`} feed={feed} />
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

function ChangeButton({ label, text, path, feed }: { label: string; text: string; path: string; feed: Feed }) {
  const { send, busy, problem } = useChange(feed);
  return (
    <>
      <button type="button" aria-label={label} disabled={busy} onClick={() => void send(path)} className={buttonClass.quiet}>
        {text}
      </button>
      <Problem text={problem} />
    </>
  );
}
