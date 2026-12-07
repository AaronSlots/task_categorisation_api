using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;
using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Calendar;

namespace TaskCategorisation.Api.Functions;

public sealed class CalendarFunctions(IEntraAuthenticator authenticator, ICalendarService calendar)
{
    private const string Tag = "Calendar";
    private static readonly TimeSpan MaxRange = TimeSpan.FromDays(62);

    [Function("Calendar_ListEvents")]
    [OpenApiOperation("Calendar_ListEvents", Tag, Summary = "List calendar events", Description = "Returns the signed-in user's Microsoft 365 calendar events between from and to (at most 62 days), for example to find a free slot before scheduling a task. Uses the user's own calendar through Microsoft Graph; the user must have consented to calendar access.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiParameter("from", In = ParameterLocation.Query, Required = true, Type = typeof(DateTimeOffset), Description = "Start of the range (ISO 8601).")]
    [OpenApiParameter("to", In = ParameterLocation.Query, Required = true, Type = typeof(DateTimeOffset), Description = "End of the range (ISO 8601), after from.")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(List<CalendarEvent>), Description = "The events, in UTC.")]
    [OpenApiResponseWithBody(HttpStatusCode.BadRequest, "application/problem+json", typeof(ProblemDetails), Description = "from or to is missing, invalid or the range is too long.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    [OpenApiResponseWithBody(HttpStatusCode.Conflict, "application/problem+json", typeof(ProblemDetails), Description = "The calendar is not available: no consent yet or no mailbox.")]
    [OpenApiResponseWithBody(HttpStatusCode.BadGateway, "application/problem+json", typeof(ProblemDetails), Description = "Microsoft Graph failed.")]
    public async Task<IActionResult> ListEvents(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "calendar/events")] HttpRequest req,
        CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        if (!auth.Succeeded) return auth.Failure!;

        if (!DateTimeOffset.TryParse(req.Query["from"], out var from) || !DateTimeOffset.TryParse(req.Query["to"], out var to) || to <= from || to - from > MaxRange)
        {
            return ApiResults.Problem(StatusCodes.Status400BadRequest, "from and to must be ISO 8601 date-times, with to after from and at most 62 days apart.");
        }

        try
        {
            return new OkObjectResult(await calendar.ListAsync(auth, from, to, ct));
        }
        catch (CalendarAccessException ex)
        {
            return ApiResults.Problem(StatusCodes.Status409Conflict, "The calendar is not available.", ex.Message);
        }
        catch (CalendarException ex)
        {
            return ApiResults.Problem(StatusCodes.Status502BadGateway, "Microsoft Graph failed.", ex.Message);
        }
    }
}
