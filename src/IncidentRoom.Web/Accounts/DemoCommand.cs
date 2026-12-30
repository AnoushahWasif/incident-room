using IncidentRoom.Core.Incidents;

namespace IncidentRoom.Web.Accounts;

/// <summary>
/// <c>demo</c>: three made-up people and one incident to try the app with. All three get the password in
/// App:DemoPassword. Running it again changes nothing. Not for a real installation.
/// </summary>
internal static class DemoCommand
{
    private static readonly (string Name, string Email)[] People =
        [("Ada", "ada@example.test"), ("Ben", "ben@example.test"), ("Cleo", "cleo@example.test")];

    // Always the same, so a second run is recognised as a repeat.
    private static readonly Guid Incident = new("019b7000-0000-7000-8000-000000000001");

    public static async Task<int> RunAsync(
        IServiceProvider services, string? password, TextWriter output, CancellationToken cancellationToken)
    {
        if (password is null || password.Length is < Users.MinPassword or > Users.MaxPassword)
        {
            await output.WriteLineAsync($"Refused: App:DemoPassword must be {Users.MinPassword} to {Users.MaxPassword} characters.");
            return 1;
        }
        var users = services.GetRequiredService<Users>();
        var ids = new List<Guid>();
        foreach (var (name, email) in People)
        {
            ids.Add(await users.CreateAsync(email, name, password, cancellationToken)
                ?? await users.FindAsync(email, cancellationToken)
                ?? throw new InvalidOperationException($"{email} is taken by an account that's disabled."));
        }
        var (ada, ben, cleo) = (ids[0], ids[1], ids[2]);
        var store = services.GetRequiredService<IncidentStore>();
        await store.OpenAsync(Incident, ada, "Laptop stolen from a car", 2, cancellationToken);
        await store.SetMemberAsync(Incident, Step(2), ada, ben, Roles.Responder, cancellationToken);
        await store.SetMemberAsync(Incident, Step(3), ada, cleo, Roles.Viewer, cancellationToken);
        await store.AddNoteAsync(Incident, Step(4), ada,
            "Taken from a parked car around 18:30. The disk is encrypted and the screen was locked.", cancellationToken);
        await store.AddTaskAsync(Incident, Step(5), ada, "End all sessions of the laptop's owner", ben, cancellationToken);
        await store.AddTaskAsync(Incident, Step(6), ada, "Report it to the police", ada, cancellationToken);
        await store.AddNoteAsync(Incident, Step(7), ben, "The laptop hasn't been online since 18:12.", cancellationToken);
        await output.WriteLineAsync($"Ready. Sign in as {string.Join(", ", People.Select(p => p.Email))}.");
        return 0;
    }

    private static Guid Step(int number) => new($"019b7000-0000-7000-8000-{number:D12}");
}
