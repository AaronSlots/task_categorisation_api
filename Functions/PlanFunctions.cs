using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;
using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Plans;

namespace TaskCategorisation.Api.Functions;

public sealed class PlanFunctions(IEntraAuthenticator authenticator, IPlanGuard plans)
{
    [Function("Plan_Get")]
    [OpenApiOperation("Plan_Get", "Plan", Summary = "Get my plan", Description = "Returns the limits of the caller's plan and what the caller currently uses. Without a paid subscription the free plan applies (2 roles, 3 goals, 10 tasks); creating more returns 403.")]
    [OpenApiSecurity("entra", SecuritySchemeType.OAuth2, Flows = typeof(EntraOAuthFlows))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(PlanInfo), Description = "The plan limits and usage.")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Unauthorized, Description = "Missing or invalid access token.")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/plan")] HttpRequest req, CancellationToken ct)
    {
        var auth = await authenticator.AuthenticateAsync(req, ct);
        return auth.Succeeded ? new OkObjectResult(await plans.GetAsync(auth, ct)) : auth.Failure!;
    }
}
