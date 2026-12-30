import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import type { IncidentEvent } from './api';
import { Shell } from './App';
import { openConnection } from './live/connection';
import type { LiveConnection } from './live/follower';
import { ada, details, fakeApi, note, opened, signedIn } from './test/fakeServer';

vi.mock('./live/connection', () => ({ openConnection: vi.fn() }));

/** A live connection the test holds the other end of. */
function live(newest: number | null) {
  let onEvents: (events: IncidentEvent[]) => void = () => undefined;
  let onRemoved: () => void = () => undefined;
  let onClose: () => void = () => undefined;
  const connection: LiveConnection = {
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
    join: () => Promise.resolve(newest),
    onEvents: (listener) => (onEvents = listener),
    onRemoved: (listener) => (onRemoved = listener),
    onClose: (listener) => (onClose = listener),
  };
  vi.mocked(openConnection).mockReturnValue(connection);
  return {
    push: (...events: IncidentEvent[]) => act(async () => onEvents(events)),
    remove: () => act(async () => onRemoved()),
    cut: () => act(async () => onClose()),
  };
}

function open(path = '/') {
  render(
    <MemoryRouter initialEntries={[path]}>
      <Shell />
    </MemoryRouter>,
  );
  return userEvent.setup();
}

const incidentRoutes = {
  'GET /session': signedIn,
  'GET /incidents/i1': { status: 200, body: details() },
  'GET /incidents/i1/events?after=0': { status: 200, body: [opened] },
};
const timeline = async () => within(await screen.findByRole('list', { name: 'Timeline, newest first' }));

test('signing in shows the page that was asked for', async () => {
  const calls = fakeApi({
    ...incidentRoutes,
    'GET /session': { status: 401 },
    'POST /session': (call) =>
      (call.body as { password: string }).password === 'right' ? signedIn : { status: 401, body: { title: 'Sign-in failed', detail: 'The email or password is wrong.' } },
  });
  live(1);
  const user = open('/incidents/i1');

  await user.type(await screen.findByLabelText('Email'), 'ada@example.test');
  await user.type(screen.getByLabelText('Password'), 'wrong');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('The email or password is wrong.');
  await user.clear(screen.getByLabelText('Password'));
  await user.type(screen.getByLabelText('Password'), 'right');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(await screen.findByRole('heading', { name: 'Leaked key' })).toBeInTheDocument();
  expect(calls.filter((c) => c.method === 'POST')).toHaveLength(2);
});

test('the list shows incidents and opening one goes to it', async () => {
  let id = '';
  fakeApi({
    'GET /session': signedIn,
    'GET /incidents': { status: 200, body: [details({ status: 'closed' }).incident] },
    'POST /incidents': (call) => {
      ({ id } = call.body as { id: string });
      return { status: 200, body: opened };
    },
  });
  live(null);
  const user = open();

  const list = within(await screen.findByRole('list', { name: 'Incidents' }));
  expect(list.getByRole('link', { name: 'Leaked key' })).toHaveAttribute('href', '/incidents/i1');
  expect(list.getByText('Critical')).toBeInTheDocument();
  expect(list.getByText(/Closed/)).toBeInTheDocument();
  await user.type(screen.getByLabelText('What happened?'), 'Stolen laptop');
  await user.click(screen.getByRole('button', { name: 'Open incident' }));

  expect(await screen.findByRole('heading', { name: 'No such incident' })).toBeInTheDocument();
  expect(id).toMatch(/^[0-9a-f-]{36}$/);
});

test('someone else’s note appears by itself, as plain text', async () => {
  fakeApi(incidentRoutes);
  const connection = live(1);
  open('/incidents/i1');
  expect(await screen.findByText('Live: changes show up by themselves.')).toBeInTheDocument();

  await connection.push(note(2, '<img src=x onerror=alert(1)> key revoked'));

  const items = (await timeline()).getAllByRole('listitem');
  expect(items).toHaveLength(2);
  expect(items[0]).toHaveTextContent('#2 · Ben');
  expect(items[0]).toHaveTextContent('<img src=x onerror=alert(1)> key revoked');
  expect(document.querySelector('img')).toBeNull();
});

test('a lost connection is said plainly, and what was missed appears', async () => {
  let missed: IncidentEvent[] = [];
  fakeApi({ ...incidentRoutes, 'GET /incidents/i1/events?after=1': () => ({ status: 200, body: missed }) });
  const connection = live(1);
  open('/incidents/i1');
  await screen.findByText('Live: changes show up by themselves.');

  vi.mocked(openConnection).mockReturnValue({
    start: () => Promise.reject(new Error('offline')),
    stop: () => Promise.resolve(),
    join: () => Promise.resolve(null),
    onEvents: () => undefined,
    onRemoved: () => undefined,
    onClose: () => undefined,
  });
  await connection.cut();
  expect(await screen.findByText(/Connection lost. This page may be out of date/)).toBeInTheDocument();
  missed = [note(2, 'while you were away')];
  live(2);

  expect(await screen.findByText('while you were away', undefined, { timeout: 5000 })).toBeInTheDocument();
  expect(screen.getByText('Live: changes show up by themselves.')).toBeInTheDocument();
});

test('a note that got no answer is sent again with the same id, and shown once', async () => {
  let tries = 0;
  const calls = fakeApi({
    ...incidentRoutes,
    'POST /incidents/i1/notes': (call) => {
      tries++;
      const { text, requestId } = call.body as { text: string; requestId: string };
      return tries === 1 ? 'no answer' : { status: 200, body: note(2, text, requestId) };
    },
  });
  const connection = live(1);
  const user = open('/incidents/i1');

  await user.type(await screen.findByLabelText('Add a note'), 'Called the bank');
  await user.click(screen.getByRole('button', { name: 'Add note' }));

  await waitFor(() => expect(screen.getByLabelText('Add a note')).toHaveValue(''), { timeout: 3000 });
  await connection.push(note(2, 'Called the bank'));
  expect((await timeline()).getAllByText('Called the bank')).toHaveLength(1);
  const ids = calls.filter((c) => c.method === 'POST').map((c) => (c.body as { requestId: string }).requestId);
  expect(ids).toHaveLength(2);
  expect(new Set(ids).size).toBe(1);
});

test('a refused note is explained and stays in the box', async () => {
  fakeApi({ ...incidentRoutes, 'POST /incidents/i1/notes': { status: 409, body: { title: 'This incident is closed' } } });
  live(1);
  const user = open('/incidents/i1');

  await user.type(await screen.findByLabelText('Add a note'), 'too late');
  await user.click(screen.getByRole('button', { name: 'Add note' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('This incident is closed');
  expect(screen.getByLabelText('Add a note')).toHaveValue('too late');
});

test.each([
  ['viewer', [], ['Add note', 'Save', 'Close incident', 'Remove Ben']],
  ['responder', ['Add note'], ['Save', 'Close incident', 'Remove Ben']],
  ['lead', ['Add note', 'Save', 'Close incident', 'Remove Ben'], ['Remove Ada']],
] as const)('a %s sees only what they can do', async (myRole, shown, hidden) => {
  fakeApi({ ...incidentRoutes, 'GET /incidents/i1': { status: 200, body: details({ myRole }) } });
  live(1);
  open('/incidents/i1');
  await screen.findByRole('heading', { name: 'Leaked key' });

  shown.forEach((name) => expect(screen.getByRole('button', { name })).toBeInTheDocument());
  hidden.forEach((name) => expect(screen.queryByRole('button', { name })).not.toBeInTheDocument());
});

test('closing asks first, and then nobody can add anything', async () => {
  let closed = false;
  fakeApi({
    ...incidentRoutes,
    'GET /incidents/i1': () => ({ status: 200, body: closed ? details({ status: 'closed', lastEvent: 2 }) : details() }),
    'POST /incidents/i1/close': () => {
      closed = true;
      return { status: 200, body: { ...opened, number: 2, kind: 'incident.closed', data: {} } };
    },
  });
  live(1);
  const user = open('/incidents/i1');

  await user.click(await screen.findByRole('button', { name: 'Close incident' }));
  expect(closed).toBe(false);
  await user.click(screen.getByRole('button', { name: 'Close it' }));

  expect(await screen.findByText('Closed the incident.')).toBeInTheDocument();
  await waitFor(() => expect(screen.queryByLabelText('Add a note')).not.toBeInTheDocument());
  expect(screen.getByText('Closed')).toBeInTheDocument();
});

test('someone removed while looking sees no more of it', async () => {
  fakeApi(incidentRoutes);
  const connection = live(1);
  open('/incidents/i1');
  await screen.findByRole('heading', { name: 'Leaked key' });

  await connection.remove();

  expect(await screen.findByRole('heading', { name: 'You’re no longer on this incident' })).toBeInTheDocument();
  expect(screen.queryByText('Leaked key')).not.toBeInTheDocument();
});

test('a session that ended leads to signing in again', async () => {
  let ended = false;
  fakeApi({
    ...incidentRoutes,
    'POST /incidents/i1/notes': () => {
      ended = true;
      return { status: 401 };
    },
  });
  live(1);
  const user = open('/incidents/i1');
  expect(await screen.findByText(ada.name)).toBeInTheDocument();

  await user.type(await screen.findByLabelText('Add a note'), 'hello');
  await user.click(screen.getByRole('button', { name: 'Add note' }));

  expect(await screen.findByRole('heading', { name: 'Sign in to Incident room' })).toBeInTheDocument();
  expect(ended).toBe(true);
});
