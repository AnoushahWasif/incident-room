# incident-room

[![CI](https://github.com/AnoushahWasif/incident-room/actions/workflows/ci.yml/badge.svg)](https://github.com/AnoushahWasif/incident-room/actions/workflows/ci.yml)

A shared page for handling a security incident, where everyone sees each change live and nobody quietly misses one.

![Ada and Ben's screens side by side. Ben's connection drops, Ada adds two notes, and both appear on Ben's screen once it's back](docs/images/two-people.gif)

When a laptop is stolen or a key leaks, a few people work on it at once. They need to see who is doing what, and afterwards they need an honest record of what happened when. incident-room gives each incident a timeline, tasks, a severity and the people on it.

Showing changes live is the easy half. The hard half is what happens when wifi drops, a server restarts, or two people press the button together. So every change is a numbered event in PostgreSQL. A browser that sees 42 after 40 knows it missed one and asks for it.

## What it does

- **Live updates.** A change is sent to everyone on the incident. The page says when the connection is lost, reconnects by itself and fills in what was missed.
- **Two people, one task.** The first change is saved. The second person keeps what they typed, sees what it says now, and chooses.
- **Safe retries.** A change that got no answer is sent again and saved once.
- **More than one server.** A change made through one copy reaches people on another. If a copy dies, people move to the next one and miss nothing.
- **Roles per incident.** Viewers read, responders add notes and work on tasks, and leads also change the severity, add and remove people and close it. To anyone else the incident looks like it doesn't exist. Someone removed gets nothing more, even while connected.
- **A timeline the app can't rewrite.** The app's database login can add events, but can't change or delete them, or choose their number or time. The database's owner still could.

![Ada edits a task that Ben has just changed, and is shown Ben's version with the choice to keep it or save over it](docs/images/same-task.png)

## Try it

You need Docker with Compose, and Bash (Git Bash works on Windows).

```bash
git clone https://github.com/AnoushahWasif/incident-room.git
cd incident-room
scripts/make-env.sh          # once: random passwords in .env
docker compose up --build
```

Open <https://localhost:8443>. The certificate is made on the spot, so the browser warns once. Sign in as `ada@example.test` with the `DEMO_PASSWORD` from `.env`, and as `ben@example.test` in a private window. To see a server die, run `docker compose kill app1` while you work.

## How it works

```mermaid
flowchart LR
  B[React page] -->|"changes: HTTP"| P[Proxy]
  P --> A1[Server, copy 1]
  P --> A2[Server, copy 2]
  A1 & A2 -->|"live updates: SignalR"| B
  A1 & A2 -->|change + event, one transaction| D[(PostgreSQL)]
  D -->|"NOTIFY: this incident has something new"| A1 & A2
```

A live message is only a shortcut. The numbered events in the database are the truth, so a lost message costs a moment and never a missed change. The decisions, their costs and the threat model are in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

**Built with** C# on .NET 10, ASP.NET Core with SignalR, PostgreSQL 18 with plain SQL, React and TypeScript, Docker Compose with Caddy.

## Results

Measured in CI with real copies of the server ([how, and what it doesn't show](docs/MEASUREMENTS.md)):

- **0 updates missed** by 100 people during 1,400 changes, while 285 connections were cut and one server was killed mid-burst. With catching up switched off, the same test finds 5,308 misses.
- **12 ms** from one person's change to another's screen with 500 people connected (middle; 95% arrive within 20 ms). That's on one machine, without a real network.
- **0 updates** reached any of 50 people after they were removed.

The measurements also found a real problem: one very busy incident could use up the database connections of all the others. That's fixed.

## Tests

- .NET tests against a real PostgreSQL. One table lists every endpoint and what each kind of person gets, and an endpoint without a line there fails the build.
- Web tests, including 500 events with random losses, repeats and cuts.
- Two people in two browsers on the whole Compose stack: a dropped connection, a task they both edit, a killed server, someone removed. axe checks accessibility.
- Gitleaks, Semgrep and Trivy on every change.

`dotnet test` needs the .NET 10 SDK and Docker. `npm test` in `web/` needs Node 22.

## What's where

```
src/IncidentRoom.Core    incidents, numbered events, the database migrations
src/IncidentRoom.Web     the HTTP API, sign-in, live updates; serves the page
web/                     the React page and the browser tests
tests/                   .NET tests
tools/IncidentRoom.Load  the load and fault measurements
deploy/, compose.yaml    the local stack
docs/                    architecture, threat model, measurements
```

## Limits

- **It isn't running anywhere.** It has only run in CI, with made-up people and incidents.
- **Accounts are basic.** They're made with a command on the server (`add-user`). There's no sign-up, password reset or second factor.
- **Someone who knows an email can keep that account locked** by guessing passwords. The limit per address slows that down but doesn't stop it.
- A closed incident can't be opened again, and a task can't be deleted, only marked done.
- No email, phone or chat alerts.
- The browser tests use Chromium only.

## License

[MIT](LICENSE)
