import { useEffect, useState } from 'react';
import { BrowserRouter, Link, Route, Routes, useParams } from 'react-router';
import { fetchMe, onSignedOut, signOut, type Me } from './api';
import { IncidentPage } from './pages/IncidentPage';
import { IncidentsPage } from './pages/IncidentsPage';
import { SignInPage } from './pages/SignInPage';
import { buttonClass } from './ui';

export function App() {
  return (
    <BrowserRouter>
      <Shell />
    </BrowserRouter>
  );
}

export function Shell() {
  // undefined: not known yet.
  const [me, setMe] = useState<Me | null | undefined>(undefined);
  const [unreachable, setUnreachable] = useState(false);

  useEffect(() => onSignedOut(() => setMe(null)), []);
  useEffect(() => {
    fetchMe().then(setMe, () => setUnreachable(true));
  }, []);

  if (me === undefined) {
    return (
      <p role={unreachable ? 'alert' : 'status'} className="p-4">
        {unreachable ? 'Couldn’t reach the server. Reload the page to try again.' : 'Loading…'}
      </p>
    );
  }
  if (me === null) {
    // The address stays, so signing in shows the page that was asked for.
    return <SignInPage onSignedIn={setMe} />;
  }
  return (
    <>
      <header className="border-b border-slate-300 bg-slate-50">
        <div className="mx-auto flex max-w-5xl flex-wrap items-center gap-x-4 gap-y-2 px-4 py-3">
          <Link to="/" className="font-semibold hover:underline">
            Incident room
          </Link>
          <span className="ml-auto truncate text-sm">{me.name}</span>
          <button
            type="button"
            className={buttonClass.quiet}
            onClick={() => {
              // Signed out on screen even if the request fails.
              signOut()
                .catch(() => undefined)
                .finally(() => setMe(null));
            }}
          >
            Sign out
          </button>
        </div>
      </header>
      <main className="mx-auto max-w-5xl px-4 py-6">
        <Routes>
          <Route index element={<IncidentsPage />} />
          <Route path="/incidents/:id" element={<IncidentRoute me={me} />} />
          <Route path="*" element={<p>There’s nothing at this address.</p>} />
        </Routes>
      </main>
    </>
  );
}

function IncidentRoute({ me }: { me: Me }) {
  const { id = '' } = useParams();
  return <IncidentPage key={id} id={id} me={me} />;
}
