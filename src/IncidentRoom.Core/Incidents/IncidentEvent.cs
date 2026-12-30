namespace IncidentRoom.Core.Incidents;

/// <summary>One thing that happened in an incident.</summary>
/// <param name="Number">1, 2, 3 and so on within the incident, with none missing.</param>
/// <param name="Data">A JSON object. What's in it depends on the kind.</param>
public sealed record IncidentEvent(
    Guid IncidentId, int Number, Guid RequestId, Guid AuthorId, string Kind, string Data, DateTimeOffset At);

/// <param name="RequestId">Made up by the sender, and the same each time it sends this change.</param>
public sealed record EventDraft(Guid RequestId, Guid AuthorId, string Kind, string Data);

public static class EventKinds
{
    public const string Opened = "incident.opened";
    public const string Note = "note.added";
}

public enum AppendOutcome
{
    Added,

    /// <summary>The same change was saved before. The event is the one saved then.</summary>
    Repeated,

    /// <summary>The request id was used before for something else, so nothing was saved.</summary>
    RequestIdReused,
    NoSuchIncident,
}

/// <param name="Saved">Set when the outcome is Added or Repeated.</param>
public sealed record AppendResult(AppendOutcome Outcome, IncidentEvent? Saved);
