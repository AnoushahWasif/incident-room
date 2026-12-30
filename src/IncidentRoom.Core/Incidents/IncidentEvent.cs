namespace IncidentRoom.Core.Incidents;

/// <summary>One thing that happened in an incident.</summary>
/// <param name="Number">1, 2, 3 and so on within the incident, with none missing.</param>
/// <param name="Data">A JSON object. What's in it depends on the kind.</param>
public sealed record IncidentEvent(
    Guid IncidentId, int Number, Guid RequestId, Guid AuthorId, string Kind, string Data, DateTimeOffset At);

/// <param name="RequestId">Made up by the sender, and the same each time it sends this change.</param>
internal sealed record EventDraft(Guid RequestId, Guid AuthorId, string Kind, string Data);

public static class EventKinds
{
    public const string Opened = "incident.opened";
    public const string Closed = "incident.closed";
    public const string Note = "note.added";
    public const string MemberSet = "member.set";
    public const string MemberRemoved = "member.removed";
    public const string SeverityChanged = "severity.changed";
    public const string TaskAdded = "task.added";
    public const string TaskChanged = "task.changed";
}

public enum ChangeOutcome
{
    Added,

    /// <summary>The same change was saved before. The event is the one saved then.</summary>
    Repeated,

    /// <summary>The request id was used before for something else, so nothing was saved.</summary>
    RequestIdReused,

    /// <summary>There is no such incident, or the author isn't on it. The two aren't told apart.</summary>
    NoSuchIncident,
    RoleTooLow,
    IncidentClosed,
    NoSuchUser,
    NoSuchTask,

    /// <summary>Tasks can only go to someone who may work on the incident.</summary>
    CannotBeAssigned,

    /// <summary>Someone else changed it after the author last saw it.</summary>
    ChangedMeanwhile,

    /// <summary>It's already the way the change would make it.</summary>
    NothingToChange,

    /// <summary>It would leave the incident without a lead.</summary>
    LastLead,
}

/// <param name="Saved">Set when the outcome is Added or Repeated.</param>
/// <param name="ChangedAt">Set when the outcome is ChangedMeanwhile: the number of the event that got there first.</param>
public sealed record ChangeResult(ChangeOutcome Outcome, IncidentEvent? Saved, int? ChangedAt = null);

/// <summary>What a task should become.</summary>
public sealed record TaskState(string Title, Guid? AssigneeId, bool Done);

public sealed record IncidentSummary(
    Guid Id, string Title, short Severity, string Status, int LastEvent, DateTimeOffset OpenedAt, string MyRole);

public sealed record IncidentMember(Guid UserId, string Name, string Email, string Role);

/// <summary>What there is to send, and to whom, at one moment.</summary>
/// <param name="SessionVersions">Everyone on the incident who can sign in, with the session version that counts.</param>
public sealed record LiveSlice(
    int LastEvent, IReadOnlyList<IncidentEvent> Events, IReadOnlyDictionary<Guid, int> SessionVersions);

public sealed record Person(Guid Id, string Name);

/// <param name="People">Everyone the timeline mentions, also people who are no longer on the incident.</param>
public sealed record IncidentDetails(
    IncidentSummary Incident, IReadOnlyList<IncidentMember> Members, IReadOnlyList<Person> People);
