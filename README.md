# incident-room

A shared page for handling a security incident, where everyone sees each change live and nobody quietly misses one.

When a laptop is stolen or a key leaks, a few people work on it at once. They need to see who is doing what, and afterwards they need an honest record of what happened when. incident-room gives each incident a status, a severity, tasks and a timeline.

Showing changes live is the easy half. The hard half is what happens when wifi drops, a server restarts, or two people press the button together. So every change is a numbered event in PostgreSQL. A browser that sees 42 after 40 knows it missed one and asks for it.

**Status: just started.** There is no app to run yet. What works is listed below, and the plan is in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md#plan).

## Built with

C# on .NET 10 and PostgreSQL 18. ASP.NET Core with SignalR and a React app come in later steps.

## Limits

- All incidents are made up. Don't put real ones in.
- No email, phone or chat alerts.

## License

[MIT](LICENSE)
