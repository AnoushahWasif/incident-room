import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { fetchIncidents, messageFor, sendChange, type Incident } from '../api';
import { severities } from '../names';
import { Problem, Severity, Time, buttonClass, inputClass } from '../ui';

export function IncidentsPage() {
  const [incidents, setIncidents] = useState<Incident[] | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  useEffect(() => {
    const load = () => {
      fetchIncidents().then(
        (loaded) => {
          setIncidents(loaded);
          setProblem(null);
        },
        (e: unknown) => setProblem(messageFor(e)),
      );
    };
    load();
    // This list isn't live, so it's read again when someone comes back to it.
    window.addEventListener('focus', load);
    return () => window.removeEventListener('focus', load);
  }, []);

  return (
    <>
      <h1 className="text-2xl font-semibold">Your incidents</h1>
      <div className="mt-4 space-y-4">
        <Problem text={problem} />
        {incidents === null && problem === null && <p role="status">Loading…</p>}
        {incidents?.length === 0 && <p>You aren’t on any incident. Open one below, or ask a lead to add you.</p>}
        {incidents !== null && incidents.length > 0 && (
          <ul aria-label="Incidents" className="divide-y divide-slate-200 rounded border border-slate-300 bg-white">
            {incidents.map((incident) => (
              <li key={incident.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 p-3">
                <Severity level={incident.severity} />
                <Link to={`/incidents/${incident.id}`} className="min-w-0 font-medium break-words underline">
                  {incident.title}
                </Link>
                <span className="ml-auto text-sm text-slate-700">
                  {incident.status === 'closed' ? 'Closed' : 'Open'} · <Time at={incident.openedAt} />
                </span>
              </li>
            ))}
          </ul>
        )}
      </div>
      <OpenForm />
    </>
  );
}

function OpenForm() {
  const navigate = useNavigate();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  // Kept while the form is unchanged, so pressing the button again after a failure can't open two.
  const id = useRef<string | null>(null);

  async function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    id.current ??= crypto.randomUUID();
    setBusy(true);
    setProblem(null);
    try {
      await sendChange('/incidents', { id: id.current, title: String(form.get('title')), severity: Number(form.get('severity')) });
      await navigate(`/incidents/${id.current}`);
    } catch (e) {
      setProblem(messageFor(e));
      setBusy(false);
    }
  }

  return (
    <form
      onSubmit={(e) => void onSubmit(e)}
      onChange={() => {
        id.current = null;
      }}
      className="mt-8 max-w-md space-y-4"
    >
      <h2 className="text-xl font-semibold">Open an incident</h2>
      <Problem text={problem} />
      <label className="block">
        What happened?
        <input name="title" required maxLength={200} className={inputClass} />
      </label>
      <label className="block">
        Severity
        <select name="severity" defaultValue="2" className={inputClass}>
          {severities.map((name, i) => (
            <option key={name} value={i + 1}>
              {name}
            </option>
          ))}
        </select>
      </label>
      <button type="submit" disabled={busy} className={buttonClass.main}>
        {busy ? 'Opening…' : 'Open incident'}
      </button>
    </form>
  );
}
