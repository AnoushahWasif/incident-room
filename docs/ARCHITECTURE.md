# Architecture

Status: all 8 steps of the plan are done.

## What it is

When something goes wrong (a stolen laptop, a leaked key), a few people work on it at once. They need to see who is doing what, right now, and afterwards they need an honest record of what happened when.

incident-room gives each incident a shared page: status, severity, tasks and a timeline. A change by one person shows up for everyone else at once.

The hard part isn't showing changes live. It's making sure nobody quietly misses one when their wifi drops, a server restarts, or two people press the button together. That is what this project builds, tests and measures.

## Who uses it

- **Responder:** opens incidents, posts updates, takes and finishes tasks.
- **Lead:** also changes severity, adds and removes people, closes the incident.
- **Viewer:** follows along and changes nothing.

Roles are per incident. Someone who isn't on an incident can't tell that it exists.

## Parts

```mermaid
flowchart LR
  B[React app] -->|"changes: HTTP"| A1[ASP.NET Core, copy 1]
  A1 -->|"live updates: SignalR"| B
  B2[Another person] --> A2[ASP.NET Core, copy 2]
  A2 --> B2
  A1 & A2 -->|change + event, one transaction| P[(PostgreSQL)]
  P -->|"NOTIFY: incident 7 is at 42"| A1 & A2
```

## How a change reaches everyone

1. The browser sends the change over HTTP with an id it made up, so a retry can't apply it twice.
2. The server checks the role, then saves the change and a timeline event in one transaction. Events are numbered per incident: 1, 2, 3, with no gaps.
3. PostgreSQL tells every copy of the server that the incident has a new event.
4. Each copy reads the new events and sends them to the people it has connected.
5. The browser knows the last number it has. If it sees 42 after 40, or reconnects, it asks for what it missed.

A live message is only ever a shortcut. The numbered events in the database are the truth, so a lost message costs a moment and never a missed update.

## Decisions

| Decision | Why | Cost |
|---|---|---|
| Numbered events, with catch-up by number | The browser can tell by itself that it missed something | Changes to one incident are saved one at a time. They wait in memory, so they don't hold database connections meanwhile |
| Changes over HTTP, SignalR only for sending out | Normal status codes, retries and security checks | Two channels |
| PostgreSQL NOTIFY between server copies | No Redis to run | Messages can be lost, so each copy also looks for itself every 10 seconds. PostgreSQL commits transactions that notify one at a time, across all incidents, which costs about a third of the top speed ([measured](MEASUREMENTS.md)) |
| Two people editing the same thing: the second is told and shown the new value | Nobody's change disappears silently | One extra step for the second person. Each task and the severity remember the number of the event that last changed them, and a change says which number it was based on |
| A change that got no answer is sent again by itself, with the same id | The server may have saved it just before going silent | None: a repeat is recognised |
| Access is checked again when sending, not only when connecting | Someone removed from an incident stops getting updates while still connected | The members are read with the events, once per batch |
| Each connection has its own queue, and is cut when it fills up | A phone on a bad network doesn't hold up the others | That phone reconnects and catches up |
| The role is checked under the same lock as the change | Someone removed a moment ago can't slip one in | One more read per change |
| Accounts are made by an operator command, with no sign-up page | Less to attack | Not self-service |
| The app's database role can add events but not change or delete them | A mistake is corrected with a new event, so the record stays honest | The database owner still could |

## Threat model (STRIDE)

| Threat | Example | Defence |
|---|---|---|
| Spoofing | Posting as someone else | The author comes from the session, never the request |
| Spoofing | Claiming another address in `X-Forwarded-For` to get around the sign-in limit | Believed only from the networks in `App:TrustedProxies` |
| Spoofing | Guessing a password | Locked for 15 minutes after 5 wrong ones, counted before checking so guesses sent together count too. One answer for a wrong password, an unknown email and a disabled account |
| Tampering | Rewriting the timeline after the fact | Append-only by database rights |
| Repudiation | "I never closed that" | Every change is an event with who and when |
| Tampering | A note with a script in it | React shows text as text, raw HTML is banned by a lint rule, and the content security policy allows scripts only as files from this address |
| Information disclosure | Listening to an incident you aren't on, or were removed from | Membership checked on joining and on sending; unknown and forbidden give the same answer |
| Denial of service | Thousands of connections or a flood of updates | Limits per person on connections, message size and rate |
| Elevation of privilege | Another website opens a live connection with your cookie | Origin check on the connection and on every change, `SameSite=Strict` cookie |

A stolen copy of the database holds the keys that sign the session cookie, so it would let someone make a session until the keys are replaced.

Not covered: a responder can still copy what they see somewhere else.

## What gets measured

The results are in [MEASUREMENTS.md](MEASUREMENTS.md).

- **Missed or repeated updates:** many simulated people make changes while connections are cut and a server copy is killed. At the end every screen must match the database. Target 0, with the number of changes published. The same test runs with catch-up switched off, to prove it can find a miss.
- **Speed:** time from one person's click to another person's screen, middle and slowest 5%, with 10, 100 and 500 connected.
- **After removal:** how long someone removed from an incident keeps getting updates.

.NET builds and tests run in GitHub Actions, so the speed numbers come from GitHub's machines and will say so.

## What's different from access-review

Same language, different problem. access-review is about proof and approvals, one person at a time. This one is about many people at once: live connections, ordering, reconnecting and more than one server copy.

## Plan

1. Repo, CI, tables and database roles, numbered events with tests for simultaneous writes
2. Sign-in, incidents, roles per incident, the who-can-do-what tests
3. SignalR sending, catch-up by number, removal while connected
4. Two server copies with NOTIFY, and the test that kills one
5. React app: list, incident page, timeline, reconnecting state
6. Tasks, severity, two people editing the same thing
7. Load and fault measurements, report
8. Docker Compose, browser tests with two people, README with a short recording

## Limits

Runs locally with Docker Compose; no AWS and nothing paid. No email, phone or chat alerts. All incidents are made up.
