using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;
using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Calendar;
using TaskCategorisation.Api.Data;
using TaskCategorisation.Api.Models;
using TaskCategorisation.Api.Plans;

namespace TaskCategorisation.Api.Functions;

public sealed class TasksFunctions(IEntraAuthenticator authenticator, ITaskRepository tasks, ITaskCalendarSync calendar, IPlanGuard plans)
{
    private const string Tag = "Tasks";

    [Function("Tasks_List")]
    [OpenApiOperation("Tasks_List", Tag, Summary = "List tasks", Description = "Returns the signed-in user's tasks, optionally filtered, ordered by due date.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiParameter("goalId", In = ParameterLocation.Query, Required = false, Type = typeof(Guid), Description = "Only tasks of this goal.")]
    [OpenApiParameter("status", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Only tasks with this status: todo, in_progress or done.")]
    [OpenApiParameter("isUrgent", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "Only urgent or non-urgent tasks.")]
    [OpenApiParameter("isImportant", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "Only important or non-important tasks.")]
    [OpenApiParameter("syncCalendar", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "When true, tasks linked to a calendar event are first brought in step with that event: a time changed in Outlook updates scheduledAt, and a deleted event unlinks the task. Needs calendar consent; failures are reported per task in calendarSyncError.")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(List<TaskItem>), Description = "The tasks.")]
    [OpenApiResponseWithBody(HttpStatusCode.BadRequest, "application/problem+json", typeof(ProblemDetails), Description = "A filter is invalid.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    public async Task<IActionResult> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "tasks")] HttpRequest req,
        CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;

        Guid? goalId = null;
        if (req.Query.TryGetValue("goalId", out var rawGoalId))
        {
            if (!Guid.TryParse(rawGoalId, out var parsed)) return ApiResults.Problem(StatusCodes.Status400BadRequest, "goalId must be a GUID.");
            goalId = parsed;
        }

        string? status = req.Query.TryGetValue("status", out var rawStatus) ? rawStatus.ToString() : null;
        if (status is not null && !TaskStatuses.All.Contains(status))
        {
            return ApiResults.Problem(StatusCodes.Status400BadRequest, "status must be todo, in_progress or done.");
        }

        if (!TryReadBool(req, "isUrgent", out var isUrgent) || !TryReadBool(req, "isImportant", out var isImportant))
        {
            return ApiResults.Problem(StatusCodes.Status400BadRequest, "isUrgent and isImportant must be true or false.");
        }

        if (!TryReadBool(req, "syncCalendar", out var syncCalendar)) return ApiResults.Problem(StatusCodes.Status400BadRequest, "syncCalendar must be true or false.");
        var list = await tasks.ListAsync(auth.UserId, goalId, status, isUrgent, isImportant, ct);
        return new OkObjectResult(syncCalendar == true ? await calendar.PullAsync(auth, list, ct) : list);
    }

    [Function("Tasks_Get")]
    [OpenApiOperation("Tasks_Get", Tag, Summary = "Get a task")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(Guid), Description = "Task ID.")]
    [OpenApiParameter("syncCalendar", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "When true, tasks linked to a calendar event are first brought in step with that event: a time changed in Outlook updates scheduledAt, and a deleted event unlinks the task. Needs calendar consent; failures are reported per task in calendarSyncError.")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(TaskItem), Description = "The task.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    [OpenApiResponseWithBody(HttpStatusCode.NotFound, "application/problem+json", typeof(ProblemDetails), Description = "The task does not exist.")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "tasks/{id:guid}")] HttpRequest req,
        Guid id, CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;
        if (!TryReadBool(req, "syncCalendar", out var syncCalendar)) return ApiResults.Problem(StatusCodes.Status400BadRequest, "syncCalendar must be true or false.");
        if (await tasks.GetAsync(auth.UserId, id, ct) is not { } task) return ApiResults.NotFound();
        return new OkObjectResult(syncCalendar == true ? await calendar.PullAsync(auth, task, ct) : task);
    }

    [Function("Tasks_Create")]
    [OpenApiOperation("Tasks_Create", Tag, Summary = "Create a task", Description = "The task ID is generated by the server. If a goal is given, it must exist and belong to the caller. With addToCalendar=true a Microsoft 365 calendar event is created at scheduledAt and linked to the task; if only that step fails the task is still created and calendarSyncError explains why.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiRequestBody("application/json", typeof(TaskRequest), Required = true, Description = "The task to create.")]
    [OpenApiResponseWithBody(HttpStatusCode.Created, "application/json", typeof(TaskItem), Description = "The created task. The Location header points to it.")]
    [OpenApiResponseWithBody(HttpStatusCode.BadRequest, "application/problem+json", typeof(ValidationProblemDetails), Description = "The request body is invalid or the goal does not exist.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    [OpenApiResponseWithBody(HttpStatusCode.Forbidden, "application/problem+json", typeof(ProblemDetails), Description = "The plan's limit on tasks is reached. The free plan allows 2 roles, 3 goals and 10 tasks.")]
    public async Task<IActionResult> Create(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tasks")] HttpRequest req,
        CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;
        var (body, error) = await ApiResults.ReadBodyAsync<TaskRequest>(req, ct);
        if (error is not null) return error;
        if (body!.AddToCalendar == true && body.ScheduledAt is null) return CalendarNeedsSchedule();
        var limited = await plans.CheckCreateAsync(auth, PlanResource.Task, ct);
        if (limited is not null) return limited;
        var (result, task) = await tasks.CreateAsync(auth.UserId, body, ct);
        return result == WriteResult.Ok
            ? new CreatedResult($"/api/tasks/{task!.Id}", await calendar.PushAsync(auth, task, body.AddToCalendar, ct))
            : ApiResults.InvalidReference("goalId does not refer to an existing goal.");
    }

    [Function("Tasks_Update")]
    [OpenApiOperation("Tasks_Update", Tag, Summary = "Replace a task", Description = "Replaces all editable fields of the task. A task that is linked to a calendar event keeps the event in step with scheduledAt and durationMinutes (clearing scheduledAt removes the event). addToCalendar=false unlinks and deletes the event.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(Guid), Description = "Task ID.")]
    [OpenApiRequestBody("application/json", typeof(TaskRequest), Required = true, Description = "The new task values.")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(TaskItem), Description = "The updated task.")]
    [OpenApiResponseWithBody(HttpStatusCode.BadRequest, "application/problem+json", typeof(ValidationProblemDetails), Description = "The request body is invalid or the goal does not exist.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    [OpenApiResponseWithBody(HttpStatusCode.NotFound, "application/problem+json", typeof(ProblemDetails), Description = "The task does not exist.")]
    public async Task<IActionResult> Update(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "tasks/{id:guid}")] HttpRequest req,
        Guid id, CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;
        var (body, error) = await ApiResults.ReadBodyAsync<TaskRequest>(req, ct);
        if (error is not null) return error;
        if (body!.AddToCalendar == true && body.ScheduledAt is null) return CalendarNeedsSchedule();
        var (result, task) = await tasks.UpdateAsync(auth.UserId, id, body, ct);
        return result switch
        {
            WriteResult.Ok => new OkObjectResult(await calendar.PushAsync(auth, task!, body.AddToCalendar, ct)),
            WriteResult.NotFound => ApiResults.NotFound(),
            _ => ApiResults.InvalidReference("goalId does not refer to an existing goal."),
        };
    }

    [Function("Tasks_Delete")]
    [OpenApiOperation("Tasks_Delete", Tag, Summary = "Delete a task", Description = "Soft-deletes the task and, best effort, deletes its calendar event.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(Guid), Description = "Task ID.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.NoContent, Description = "The task was deleted.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    [OpenApiResponseWithBody(HttpStatusCode.NotFound, "application/problem+json", typeof(ProblemDetails), Description = "The task does not exist.")]
    public async Task<IActionResult> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "tasks/{id:guid}")] HttpRequest req,
        Guid id, CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;
        var existing = await tasks.GetAsync(auth.UserId, id, ct);
        if (await tasks.DeleteAsync(auth.UserId, id, ct) != WriteResult.Ok) return ApiResults.NotFound();
        if (existing is not null) await calendar.RemoveAsync(auth, existing, ct);
        return new NoContentResult();
    }

    private static IActionResult CalendarNeedsSchedule() =>
        ApiResults.Problem(StatusCodes.Status400BadRequest, "scheduledAt is required to add a task to the calendar.");

    private static bool TryReadBool(HttpRequest req, string name, out bool? value)
    {
        value = null;
        if (!req.Query.TryGetValue(name, out var raw)) return true;
        if (!bool.TryParse(raw, out var parsed)) return false;
        value = parsed;
        return true;
    }
}
