using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace TaskCategorisation.Api.Auth;

/// <summary>
/// Outcome of authenticating a request: either the caller's Entra object ID (plus token details that extended
/// deployments use) or a ready-made error response.
/// </summary>
public sealed record AuthResult(
    Guid UserId,
    IActionResult? Failure,
    Guid TenantId = default,
    string? DisplayName = null,
    string? Email = null,
    IReadOnlyList<string>? AppRoles = null,
    IReadOnlyList<string>? Groups = null,
    IReadOnlyList<string>? DirectoryRoles = null,
    string? AccessToken = null)
{
    public bool Succeeded => Failure is null;
}

public interface IEntraAuthenticator
{
    Task<AuthResult> AuthenticateAsync(HttpRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Validates Microsoft Entra v2 access tokens issued for this API. The user ID is the token's immutable
/// <c>oid</c> claim; it is never accepted from the client. With <c>ENTRA_MULTITENANT=true</c> tokens from any work or
/// school tenant are accepted (the app registration must then be multi-tenant) and each token's issuer must match its own <c>tid</c>.
/// </summary>
public sealed class EntraAuthenticator : IEntraAuthenticator
{
    public const string RequiredScope = "access_as_user";

    private readonly ConfigurationManager<OpenIdConnectConfiguration> _configuration;
    private readonly JsonWebTokenHandler _handler = new();
    private const string PersonalAccountTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";

    private readonly string? _issuer;
    private readonly string[] _audiences;

    public EntraAuthenticator(IConfiguration configuration)
    {
        var clientId = Required(configuration, "ENTRA_API_CLIENT_ID");
        _audiences = [clientId, $"api://{clientId}"];
        string metadataTenant;
        if (string.Equals(configuration["ENTRA_MULTITENANT"], "true", StringComparison.OrdinalIgnoreCase))
        {
            metadataTenant = "organizations";
        }
        else
        {
            metadataTenant = Required(configuration, "ENTRA_TENANT_ID");
            _issuer = $"https://login.microsoftonline.com/{metadataTenant}/v2.0";
        }

        _configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
            $"https://login.microsoftonline.com/{metadataTenant}/v2.0/.well-known/openid-configuration",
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
            IssuerValidator = _issuer is null ? ValidateTenantIssuer : null,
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

        var tenantId = Guid.TryParse(identity.FindFirst("tid")?.Value, out var tid) ? tid : Guid.Empty;
        return new AuthResult(
            userId, null, tenantId,
            identity.FindFirst("name")?.Value,
            identity.FindFirst("preferred_username")?.Value ?? identity.FindFirst("email")?.Value,
            Values(identity, "roles"), Values(identity, "groups"), Values(identity, "wids"),
            header["Bearer ".Length..].Trim());
    }

    // Multi-tenant mode: the signing keys are shared, so the issuer is only trusted when it names the token's own tenant.
    private static string ValidateTenantIssuer(string issuer, SecurityToken token, TokenValidationParameters parameters)
    {
        if (token is JsonWebToken jwt
            && jwt.TryGetPayloadValue<string>("tid", out var tid)
            && Guid.TryParse(tid, out _)
            && !string.Equals(tid, PersonalAccountTenant, StringComparison.OrdinalIgnoreCase)
            && string.Equals(issuer, $"https://login.microsoftonline.com/{tid}/v2.0", StringComparison.OrdinalIgnoreCase))
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException("The token issuer is not an Entra work or school tenant.") { InvalidIssuer = issuer };
    }

    private static string[] Values(ClaimsIdentity identity, string type) =>
        identity.FindAll(type).Select(claim => claim.Value).ToArray();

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
