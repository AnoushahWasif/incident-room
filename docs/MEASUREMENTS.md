# Measurements

From [this run](https://github.com/AnoushahWasif/incident-room/actions/runs/52821819329) on 31 December 2026. `tools/IncidentRoom.Load` starts real copies of the server as separate programs and plays up to 500 made-up people, each with their own session and live connection. They follow the page's rules: show an event only if it has the next number, fetch what's missing, reconnect.

Everything runs on one GitHub machine with 4 processors and 16 GB of memory: the servers, PostgreSQL and all the people. So the times leave out a real network, and the parts compete with each other for the processor.

## Missed and repeated updates

100 people watch one incident on three copies of the server while 20 of them write. About every 40 ms someone's connection is cut. Halfway through, one copy is killed in the middle of a burst of 200 saves, and a new one starts a second later. At the end, every screen is compared with the database.

| Catching up | Changes | Connections cut | No answer, so sent again | Server errors | Lost | Saved twice | Missed on screens | Shown twice or out of order |
|---|---|---|---|---|---|---|---|---|
| On | 1,400 | 285 | 203 | 0 | 0 | 0 | **0** | 0 |
| Off | 1,400 | 293 | 200 | 0 | 0 | 0 | 5,308, on 96 of 100 screens | 0 |

The second row is there to show that the test can find a miss. It's what a page would do that only shows whatever arrives.

## Speed

One person adds a note every 100 ms or so. The time runs from sending it to its arrival on each screen.

| People connected | Arrivals timed | Middle | 95% are faster than | Slowest |
|---|---|---|---|---|
| 10 | 1,500 | 6.2 ms | 11 ms | 40 ms |
| 100 | 15,000 | 7.1 ms | 9.2 ms | 26 ms |
| 500 | 75,000 | 12 ms | 20 ms | 47 ms |

## After someone is removed

50 people were removed one at a time while someone else kept writing. None of them received an update from the removal on. Their screens said so 9 ms after pressing Remove (middle), 26 ms at the slowest.

## What taking turns costs

32 writers save notes as fast as they can for 8 seconds, straight to the database.

| | Changes saved per second |
|---|---|
| All on one incident | 529 |
| Each on their own incident | 1,341 |
| Each on their own incident, without announcing changes to the servers | 1,924 |

Changes to one incident wait for each other, because their numbers must have no gaps. PostgreSQL also makes transactions that announce something finish one at a time, across all incidents, and that takes about a third off. Both are far above what people typing can produce. If it ever mattered, the announcement would be the first thing to change.

## What the measurements found

The first complete run lost nothing, but the servers answered about 50 saves with an error: PostgreSQL had run out of connections. Changes to one incident were waiting in the database, each holding a connection, so one busy incident could have shut out everyone on the others. They now wait in the server's memory and take a connection only for their turn, and each copy uses at most 40 connections unless told otherwise. The next run had no errors.

## How far to trust this

- The times differ from run to run. Over four runs, the middle with 500 people was 10 to 12 ms, and saves per second on separate incidents were 1,078 to 1,393.
- In none of the runs did the kill hit the moment after a change was saved and before its answer went out. That case is covered by a separate test that sends the same change again on purpose.
- Cut connections were closed properly. Only the killed server vanished without a word. A phone that loses its signal is noticed later, after up to 30 seconds of silence.
- 500 people on one incident is far more than handle a real one. Many incidents at once with many people each wasn't measured.
