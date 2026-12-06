using Microsoft.OpenApi.Models;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Abstractions;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Configurations;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using TaskCategorisation.Api.Auth;

namespace TaskCategorisation.Api;

public sealed class OpenApiConfiguration : DefaultOpenApiConfigurationOptions
{
    public override OpenApiInfo Info { get; set; } = new()
    {
        Version = "1.0.0",
        Title = "Task Categorisation API",
        Description = "Manage the signed-in user's roles, goals and tasks. The user is identified by the Microsoft Entra access token; "
            + "no user ID is ever passed. Deleting a record soft-deletes it. Use **Authorize** to sign in with Microsoft Entra ID and try the endpoints.",
    };

    public override OpenApiVersionType OpenApiVersion { get; set; } = OpenApiVersionType.V3;

    public override bool ForceHttps { get; set; }
}

/// <summary>OAuth2 authorization-code flow (with PKCE in Swagger UI) against the tenant's Entra v2 endpoints.</summary>
public sealed class EntraOAuthFlows : OpenApiOAuthSecurityFlows
{
    public EntraOAuthFlows()
    {
        var tenantId = Environment.GetEnvironmentVariable("ENTRA_TENANT_ID") ?? "common";
        var clientId = Environment.GetEnvironmentVariable("ENTRA_API_CLIENT_ID") ?? "";
        var identifierUri = Environment.GetEnvironmentVariable("ENTRA_API_APP_ID_URI") is { Length: > 0 } uri ? uri : $"api://{clientId}";
        var authority = $"https://login.microsoftonline.com/{tenantId}/oauth2/v2.0";
        AuthorizationCode = new OpenApiOAuthFlow
        {
            AuthorizationUrl = new Uri($"{authority}/authorize"),
            TokenUrl = new Uri($"{authority}/token"),
            Scopes = new Dictionary<string, string>
            {
                [$"{identifierUri}/{EntraAuthenticator.RequiredScope}"] = "Access the Task Categorisation API as the signed-in user",
            },
        };
    }
}
