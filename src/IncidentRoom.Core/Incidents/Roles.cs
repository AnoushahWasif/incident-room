namespace IncidentRoom.Core.Incidents;

/// <summary>What someone may do on one incident. Each role can do everything the ones before it can.</summary>
public static class Roles
{
    public const string Viewer = "viewer";
    public const string Responder = "responder";
    public const string Lead = "lead";

    public static readonly IReadOnlyList<string> All = [Viewer, Responder, Lead];

    public static bool Covers(string role, string needed) => Rank(role) >= Rank(needed);

    private static int Rank(string role) => role switch
    {
        Viewer => 1,
        Responder => 2,
        Lead => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Not a role."),
    };
}
