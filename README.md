# incident-room

A shared page for handling a security incident, where everyone sees each change live and nobody quietly misses one.

When a laptop is stolen or a key leaks, a few people work on it at once. They need to see who is doing what, and afterwards they need an honest record of what happened when. incident-room gives each incident a status, a severity, tasks and a timeline.

Showing changes live is the easy half. The hard half is what happens when wifi drops, a server restarts, or two people press the button together. So every change is a numbered event in PostgreSQL. A browser that sees 42 after 40 knows it missed one and asks for it.

**Status: in progress.** You can sign in and handle an incident together. There's no one-command way to run it yet. What works is listed below, and the plan is in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md#plan).

## What works

- **Numbered events.** Each incident's events run 1, 2, 3 with none missing, however many people write at once and whatever fails halfway.
- **Safe retries.** The same change sent twice is saved once, and the sender gets the same answer both times.
- **A page** with your incidents, and for each one a timeline, the people on it, and what your role lets you do. It says when the connection is lost, reconnects by itself and fills in what you missed.
- **Live updates.** A change is sent to everyone on the incident over SignalR. A browser that dropped off, or sees a number missing, fetches what it missed. Someone removed or disabled gets nothing from the next event on, even while connected.
- **Tasks and severity.** Two people can change the same thing at once: the first is saved, and the second keeps what they typed, sees what it says now, and chooses. Someone who leaves the incident is taken off their tasks.
- **More than one copy of the server.** A change made through one copy reaches people connected to another. A test runs two copies as separate programs and kills one while four people write: every change is saved once, and every screen ends up complete.
- **Roles per incident.** Viewers read, responders add notes and work on tasks, and leads also change the severity, add and remove people and close it. To anyone else the incident looks like it doesn't exist. Someone removed or disabled is shut out on their next request.
- **Sign-in** with lockout, a session cookie scripts can't read, and changes accepted only from the app's own page.
- **A timeline the app can't rewrite.** The app's database login can add events, but can't change or delete them, or choose their number or time. The database's owner still could.

The tests run against a real PostgreSQL in [GitHub Actions](https://github.com/AnoushahWasif/incident-room/actions), or locally with the .NET 10 SDK and Docker (`dotnet test`) and Node 22 (`npm test` in `web/`). In CI, two people also use the real page in two browsers, one of them on a connection that drops.

## Results

Measured in CI with two or three real copies of the server ([how, and what it doesn't show](docs/MEASUREMENTS.md)):

- **0 updates missed** by 100 people during 1,400 changes, while 285 connections were cut and one server was killed mid-burst. With catching up switched off, the same test finds 5,308 misses.
- **12 ms** from one person's change to another's screen with 500 people connected (middle; 95% arrive within 20 ms). That's on one machine, without a real network.
- **0 updates** reached any of 50 people after they were removed.

The measurements also found a real problem: one very busy incident could use up the database connections of all the others. That's fixed.

## Built with

C# on .NET 10, ASP.NET Core with SignalR, and PostgreSQL 18 with plain SQL. The page is React and TypeScript, built with Vite.

## Limits

- All incidents are made up. Don't put real ones in.
- Accounts are made with a command on the server (`add-user`). There's no sign-up, password reset or second factor.
- No email, phone or chat alerts.

## License

[MIT](LICENSE)
