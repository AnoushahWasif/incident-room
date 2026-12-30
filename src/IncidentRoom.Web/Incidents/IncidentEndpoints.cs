using System.Security.Claims;
using System.Text.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Web.Accounts;
using IncidentRoom.Web.Security;

namespace IncidentRoom.Web.Incidents;

internal static class IncidentEndpoints
{
    // Together with the ban on control characters, this keeps any note under the table's 20,000 bytes.
    private const int MaxNote = 4000;
    private const int MaxTitle = 200;

    public static void MapIncidentEndpoints(this IEndpointRouteBuilder app)
    {
        var incidents = app.MapGroup("/api/incidents");
        incidents.MapGet("", async (ClaimsPrincipal user, IncidentStore store, CancellationToken ct) =>
            Results.Ok(await store.ListAsync(user.Id(), ct)));
        incidents.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, IncidentStore store, CancellationToken ct) =>
            await store.GetAsync(id, user.Id(), ct) is { } incident ? Results.Ok(incident) : NoSuchIncident());
        incidents.MapGet("/{id:guid}/events", ReadEventsAsync);

        var changes = incidents.MapGroup("").RequireRateLimiting(SecuritySetup.ChangeLimit);
        changes.MapPost("", OpenAsync);
        changes.MapPost("/{id:guid}/notes", AddNoteAsync);
        changes.MapPost("/{id:guid}/close", CloseAsync);
        changes.MapPost("/{id:guid}/severity", SetSeverityAsync);
        changes.MapPost("/{id:guid}/tasks", AddTaskAsync);
        changes.MapPost("/{id:guid}/tasks/{taskId:guid}", ChangeTaskAsync);
        changes.MapPost("/{id:guid}/members", SetMemberAsync);
        changes.MapPost("/{id:guid}/members/{userId:guid}/remove", RemoveMemberAsync);
    }

    private static async Task<IResult> ReadEventsAsync(
        Guid id, ClaimsPrincipal user, IncidentStore store, CancellationToken cancellationToken, int after = 0)
    {
        if (after < 0)
        {
            return Invalid("after", "Send the number of the last event you have, or 0.");
        }
        var events = await store.ReadAfterAsync(id, user.Id(), after, IncidentStore.MaxPage, cancellationToken);
        return events is null ? NoSuchIncident() : Results.Ok(events.Select(EventView.From));
    }

    private static async Task<IResult> OpenAsync(
        OpenRequest request, ClaimsPrincipal user, IncidentStore store, CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim() ?? "";
        if (Missing(request.Id) is { } missing)
        {
            return missing;
        }
        if (BadTitle(title) is { } badTitle)
        {
            return badTitle;
        }
        if (BadSeverity(request.Severity) is { } badSeverity)
        {
            return badSeverity;
        }
        return Answer(await store.OpenAsync(request.Id!.Value, user.Id(), title, request.Severity!.Value, cancellationToken));
    }

    private static async Task<IResult> AddNoteAsync(
        Guid id, NoteRequest request, ClaimsPrincipal user, IncidentStore store,
        CancellationToken cancellationToken)
    {
        var text = request.Text?.Trim().ReplaceLineEndings("\n") ?? "";
        if (Missing(request.RequestId) is { } missing)
        {
            return missing;
        }
        if (text.Length is 0 or > MaxNote || text.Any(c => char.IsControl(c) && c is not ('\n' or '\t')))
        {
            return Invalid("text", $"Write a note of up to {MaxNote} characters.");
        }
        return Answer(await store.AddNoteAsync(id, request.RequestId!.Value, user.Id(), text, cancellationToken));
    }

    private static async Task<IResult> CloseAsync(
        Guid id, ChangeRequest request, ClaimsPrincipal user, IncidentStore store,
        CancellationToken cancellationToken) =>
        Missing(request.RequestId)
            ?? Answer(await store.CloseAsync(id, request.RequestId!.Value, user.Id(), cancellationToken));

    private static async Task<IResult> SetSeverityAsync(
        Guid id, SeverityRequest request, ClaimsPrincipal user, IncidentStore store, CancellationToken cancellationToken) =>
        Missing(request.RequestId)
            ?? BadSeverity(request.Severity)
            ?? NotBased(request.BasedOn)
            ?? Answer(await store.SetSeverityAsync(
                id, request.RequestId!.Value, user.Id(), request.Severity!.Value, request.BasedOn!.Value, cancellationToken));

    private static async Task<IResult> AddTaskAsync(
        Guid id, AddTaskRequest request, ClaimsPrincipal user, IncidentStore store, CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim() ?? "";
        return Missing(request.RequestId)
            ?? BadTitle(title)
            ?? Answer(await store.AddTaskAsync(
                id, request.RequestId!.Value, user.Id(), title, request.AssigneeId, cancellationToken));
    }

    private static async Task<IResult> ChangeTaskAsync(
        Guid id, Guid taskId, ChangeTaskRequest request, ClaimsPrincipal user, IncidentStore store,
        CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim() ?? "";
        return Missing(request.RequestId)
            ?? BadTitle(title)
            ?? NotBased(request.BasedOn)
            ?? (request.Done is null ? Invalid("done", "Say whether it's done: true or false.") : null)
            ?? Answer(await store.ChangeTaskAsync(
                id, request.RequestId!.Value, user.Id(), taskId,
                new TaskState(title, request.AssigneeId, request.Done!.Value), request.BasedOn!.Value, cancellationToken));
    }

    private static async Task<IResult> SetMemberAsync(
        Guid id, MemberRequest request, ClaimsPrincipal user, IncidentStore store, Users users,
        CancellationToken cancellationToken)
    {
        if (Missing(request.RequestId) is { } missing)
        {
            return missing;
        }
        if (request.Role is null || !Roles.All.Contains(request.Role))
        {
            return Invalid("role", "Pick viewer, responder or lead.");
        }
        var email = request.Email?.Trim() ?? "";
        // An unknown email gets an id nobody has, so the store first checks that the caller may ask at all.
        var userId = email.Length is > 0 and <= 320 && !email.Any(char.IsControl)
            ? await users.FindAsync(email, cancellationToken) ?? Guid.Empty
            : Guid.Empty;
        return Answer(await store.SetMemberAsync(
            id, request.RequestId!.Value, user.Id(), userId, request.Role, cancellationToken));
    }

    private static async Task<IResult> RemoveMemberAsync(
        Guid id, Guid userId, ChangeRequest request, ClaimsPrincipal user, IncidentStore store,
        CancellationToken cancellationToken) =>
        Missing(request.RequestId)
            ?? Answer(await store.RemoveMemberAsync(id, request.RequestId!.Value, user.Id(), userId, cancellationToken));

    private static IResult? Missing(Guid? requestId) =>
        requestId is null || requestId == Guid.Empty
            ? Invalid("requestId", "Send an id you made up for this change, and the same one if you send it again.")
            : null;

    private static IResult? BadTitle(string title) =>
        title.Length is 0 or > MaxTitle || title.Any(char.IsControl)
            ? Invalid("title", $"Give a title of up to {MaxTitle} characters, on one line.")
            : null;

    private static IResult? BadSeverity(short? severity) =>
        severity is >= 1 and <= 4 ? null : Invalid("severity", "Pick a severity from 1 (worst) to 4.");

    private static IResult? NotBased(int? basedOn) =>
        basedOn is > 0 ? null : Invalid("basedOn", "Send the number of the event that last changed what you're changing.");

    private static IResult Answer(ChangeResult result) => result.Outcome switch
    {
        ChangeOutcome.Added or ChangeOutcome.Repeated => Results.Ok(EventView.From(result.Saved!)),
        ChangeOutcome.NoSuchIncident => NoSuchIncident(),
        ChangeOutcome.RoleTooLow => Results.Problem(
            statusCode: StatusCodes.Status403Forbidden, title: "Your role on this incident doesn't allow that"),
        ChangeOutcome.NoSuchUser => Invalid("email", "Nobody with that email has an account."),
        ChangeOutcome.RequestIdReused => Conflict("That request id was used for a different change"),
        ChangeOutcome.IncidentClosed => Conflict("This incident is closed"),
        ChangeOutcome.NothingToChange => Conflict("It's already that way"),
        ChangeOutcome.NoSuchTask => Results.Problem(
            statusCode: StatusCodes.Status404NotFound, title: "No such task on this incident"),
        ChangeOutcome.CannotBeAssigned => Invalid("assigneeId", "Pick a lead or responder on this incident."),
        // The number lets the page make sure it shows what the other person did.
        ChangeOutcome.ChangedMeanwhile => Results.Problem(
            statusCode: StatusCodes.Status409Conflict, title: "Someone else changed this first",
            extensions: new Dictionary<string, object?> { ["changedAt"] = result.ChangedAt }),
        ChangeOutcome.LastLead => Conflict("An incident needs a lead. Make someone else lead first"),
        _ => throw new InvalidOperationException($"No answer for {result.Outcome}."),
    };

    private static IResult NoSuchIncident() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such incident");

    private static IResult Conflict(string title) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

/// <param name="Id">Made up by the sender. Sending the same one again opens nothing new.</param>
internal sealed record OpenRequest(Guid? Id, string? Title, short? Severity);

internal sealed record NoteRequest(Guid? RequestId, string? Text);

internal sealed record ChangeRequest(Guid? RequestId);

internal sealed record MemberRequest(Guid? RequestId, string? Email, string? Role);

internal sealed record SeverityRequest(Guid? RequestId, short? Severity, int? BasedOn);

internal sealed record AddTaskRequest(Guid? RequestId, string? Title, Guid? AssigneeId);

/// <param name="BasedOn">The number of the event that last changed the task the sender was looking at.</param>
internal sealed record ChangeTaskRequest(Guid? RequestId, string? Title, Guid? AssigneeId, bool? Done, int? BasedOn);

internal sealed record EventView(int Number, Guid RequestId, Guid AuthorId, string Kind, JsonElement Data, DateTimeOffset At)
{
    public static EventView From(IncidentEvent e) =>
        new(e.Number, e.RequestId, e.AuthorId, e.Kind, JsonElement.Parse(e.Data), e.At);
}
