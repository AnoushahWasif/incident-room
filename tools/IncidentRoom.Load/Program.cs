using IncidentRoom.Load;

// Usage: IncidentRoom.Load <path to IncidentRoom.Web.dll> <report file>
// Needs an empty, migrated database in ConnectionStrings__App and ConnectionStrings__Migrator. It fills it with
// made-up people, and changes a function for a few seconds, so never point it at a database you care about.
if (args is not [var program, var reportFile]
    || Environment.GetEnvironmentVariable("ConnectionStrings__App") is not { Length: > 0 } database
    || Environment.GetEnvironmentVariable("ConnectionStrings__Migrator") is not { Length: > 0 } migrator)
{
    Console.Error.WriteLine("Usage: IncidentRoom.Load <IncidentRoom.Web.dll> <report file>, with both connection strings set");
    return 2;
}

var report = new Report();
await using (var world = new World(Path.GetFullPath(program), database))
{
    await world.StartServerAsync();
    await world.StartServerAsync();
    await world.AddPeopleAsync(500);

    await Scenarios.SpeedAsync(world, report, [10, 100, 500]);
    report.Line("## Missed and repeated updates");
    report.Line();
    report.Line("| Catching up | Changes | Connections cut | No answer, so sent again | Server errors | Lost | Saved twice | Missed on screens | Shown twice or out of order |");
    report.Line("|---|---|---|---|---|---|---|---|---|");
    await Scenarios.FaultsAsync(world, report, catchUp: true);
    await Scenarios.FaultsAsync(world, report, catchUp: false);
    report.Line();
    await Scenarios.RemovalAsync(world, report);
    await Scenarios.TurnsAsync(world, report, migrator);
}
await File.WriteAllTextAsync(reportFile, report.ToString());
foreach (var (error, count) in Server.Errors.OrderByDescending(e => e.Value).Take(15))
{
    Console.Error.WriteLine($"SERVER LOG {count}x: {error}");
}
foreach (var failure in report.Failures)
{
    Console.Error.WriteLine($"FAILED: {failure}");
}
return report.Failures.Count == 0 ? 0 : 1;
