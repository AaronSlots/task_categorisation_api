using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace TaskCategorisation.Api;

internal static class ApiResults
{
    public static IActionResult Problem(int status, string title, string? detail = null) =>
        new ObjectResult(new ProblemDetails { Status = status, Title = title, Detail = detail })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" },
        };

    public static IActionResult NotFound() => Problem(StatusCodes.Status404NotFound, "The resource was not found.");

    public static IActionResult Conflict(string detail) => Problem(StatusCodes.Status409Conflict, "The request conflicts with the current state.", detail);

    public static IActionResult InvalidReference(string detail) => Problem(StatusCodes.Status400BadRequest, "A referenced resource does not exist.", detail);

    /// <summary>Reads and validates a JSON body, returning a 400 response when it is missing, malformed or invalid.</summary>
    public static async Task<(T? Body, IActionResult? Error)> ReadBodyAsync<T>(HttpRequest request, CancellationToken cancellationToken)
        where T : class
    {
        T? body;
        try
        {
            body = await request.ReadFromJsonAsync<T>(cancellationToken);
        }
        catch (JsonException)
        {
            return (null, Problem(StatusCodes.Status400BadRequest, "The request body is not valid JSON."));
        }
        catch (InvalidOperationException)
        {
            return (null, Problem(StatusCodes.Status415UnsupportedMediaType, "The request body must be application/json."));
        }

        if (body is null)
        {
            return (null, Problem(StatusCodes.Status400BadRequest, "A JSON request body is required."));
        }

        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(body, new ValidationContext(body), results, validateAllProperties: true))
        {
            var errors = results
                .SelectMany(r => (r.MemberNames.Any() ? r.MemberNames : [""]).Select(m => (Member: ToCamelCase(m), r.ErrorMessage)))
                .GroupBy(e => e.Member)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage ?? "Invalid value.").ToArray());
            return (null, new BadRequestObjectResult(new ValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred.",
            }));
        }

        return (body, null);
    }

    private static string ToCamelCase(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
