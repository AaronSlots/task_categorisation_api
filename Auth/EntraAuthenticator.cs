using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace TaskCategorisation.Api.Auth;

/// <summary>Outcome of authenticating a request: either the caller's Entra object ID or a ready-made error response.</summary>
public sealed record AuthResult(Guid UserId, IActionResult? Failure)
{
    public bool Succeeded => Failure is null;
}

public interface IEntraAuthenticator
{
    Task<AuthResult> AuthenticateAsync(HttpRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Validates Microsoft Entra v2 access tokens issued for this API. The user ID is the token's immutable
/// <c>oid</c> claim; it is never accepted from the client.
/// </summary>
public sealed class EntraAuthenticator : IEntraAuthenticator
{
    public const string RequiredScope = "access_as_user";

    private readonly ConfigurationManager<OpenIdConnectConfiguration> _configuration;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly string _issuer;
    private readonly string[] _audiences;

    public EntraAuthenticator(IConfiguration configuration)
    {
        var tenantId = Required(configuration, "ENTRA_TENANT_ID");
        var clientId = Required(configuration, "ENTRA_API_CLIENT_ID");
        _issuer = $"https://login.microsoftonline.com/{tenantId}/v2.0";
        _audiences = [clientId, $"api://{clientId}"];
        _configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{_issuer}/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = true });
    }

    public async Task<AuthResult> AuthenticateAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Challenge(request, "invalid_request", "A bearer access token is required.");
        }

        var oidcConfiguration = await _configuration.GetConfigurationAsync(cancellationToken);
        var result = await _handler.ValidateTokenAsync(header["Bearer ".Length..].Trim(), new TokenValidationParameters
        {
            ValidIssuer = _issuer,
            ValidAudiences = _audiences,
            IssuerSigningKeys = oidcConfiguration.SigningKeys,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        });

        if (!result.IsValid)
        {
            return Challenge(request, "invalid_token", "The access token is invalid or expired.");
        }

        var identity = result.ClaimsIdentity;
        var scopes = identity.FindFirst("scp")?.Value.Split(' ') ?? [];
        if (!scopes.Contains(RequiredScope, StringComparer.Ordinal))
        {
            return Challenge(request, "insufficient_scope", $"The access token lacks the '{RequiredScope}' scope.", StatusCodes.Status403Forbidden);
        }

        if (!Guid.TryParse(identity.FindFirst("oid")?.Value, out var userId))
        {
            return Challenge(request, "invalid_token", "The access token has no user object ID.");
        }

        return new AuthResult(userId, null);
    }

    private static AuthResult Challenge(HttpRequest request, string error, string description, int status = StatusCodes.Status401Unauthorized)
    {
        request.HttpContext.Response.Headers.WWWAuthenticate = $"Bearer error=\"{error}\", error_description=\"{description}\"";
        return new AuthResult(Guid.Empty, new StatusCodeResult(status));
    }

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Application setting '{key}' is required.");
}
