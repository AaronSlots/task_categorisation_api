using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using TaskCategorisation.Api.Auth;

namespace TaskCategorisation.Api.Functions;

/// <summary>
/// Swagger UI with Microsoft Entra sign-in. The built-in OpenAPI extension UI cannot enable PKCE or pre-fill the
/// client ID, which a single-page-application registration requires, so this page configures Swagger UI itself.
/// </summary>
public sealed class DocsFunction(IConfiguration configuration)
{
    private const string SwaggerUiVersion = "5.17.14";

    [Function("Docs")]
    public IActionResult Run([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "docs")] HttpRequest req)
    {
        var apiClientId = configuration["ENTRA_API_CLIENT_ID"] ?? "";
        var identifierUri = configuration["ENTRA_API_APP_ID_URI"] is { Length: > 0 } uri ? uri : $"api://{apiClientId}";
        var settings = JsonSerializer.Serialize(new
        {
            specUrl = $"{req.Scheme}://{req.Host}/api/swagger.json",
            redirectUrl = $"{req.Scheme}://{req.Host}/api/oauth2-redirect.html",
            clientId = configuration["SWAGGER_CLIENT_ID"] ?? "",
            scope = $"{identifierUri}/{EntraAuthenticator.RequiredScope}",
        }).Replace("<", "\\u003c");

        var html = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <title>Task Categorisation API</title>
              <link rel="stylesheet" href="https://unpkg.com/swagger-ui-dist@{{SwaggerUiVersion}}/swagger-ui.css" />
            </head>
            <body>
              <div id="swagger-ui"></div>
              <script src="https://unpkg.com/swagger-ui-dist@{{SwaggerUiVersion}}/swagger-ui-bundle.js"></script>
              <script>
                const settings = {{settings}};
                window.ui = SwaggerUIBundle({
                  url: settings.specUrl,
                  dom_id: '#swagger-ui',
                  deepLinking: true,
                  persistAuthorization: true,
                  oauth2RedirectUrl: settings.redirectUrl,
                  presets: [SwaggerUIBundle.presets.apis],
                });
                window.ui.initOAuth({
                  clientId: settings.clientId,
                  scopes: settings.scope,
                  usePkceWithAuthorizationCodeGrant: true,
                });
              </script>
            </body>
            </html>
            """;

        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = StatusCodes.Status200OK };
    }
}
