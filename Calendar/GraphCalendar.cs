using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using TaskCategorisation.Api.Auth;

namespace TaskCategorisation.Api.Calendar;

public sealed record CalendarEvent(string Id, string? WebLink, DateTimeOffset Start, DateTimeOffset End, string? Subject, bool IsCancelled, DateTimeOffset? LastModified = null);

/// <summary>The user's calendar cannot be reached: no consent, no mailbox, or the token cannot be exchanged.</summary>
public sealed class CalendarAccessException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Graph failed in another way (throttling, outage).</summary>
public sealed class CalendarException(string message) : Exception(message);

/// <summary>Reads and writes the signed-in user's Microsoft 365 calendar through Microsoft Graph, on the user's behalf.</summary>
public interface ICalendarService
{
    Task<CalendarEvent> CreateAsync(AuthResult user, string subject, DateTimeOffset start, int minutes, CancellationToken ct);

    /// <summary>Returns null when the event no longer exists.</summary>
    Task<CalendarEvent?> UpdateAsync(AuthResult user, string eventId, string subject, DateTimeOffset start, int minutes, CancellationToken ct);

    Task DeleteAsync(AuthResult user, string eventId, CancellationToken ct);

    /// <summary>Returns null when the event no longer exists.</summary>
    Task<CalendarEvent?> GetAsync(AuthResult user, string eventId, CancellationToken ct);

    Task<IReadOnlyList<CalendarEvent>> ListAsync(AuthResult user, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>
/// Uses the on-behalf-of flow: the user's access token for this API is exchanged for a Graph token with the delegated
/// <c>Calendars.ReadWrite</c> permission. In Azure the API authenticates as itself through a federated credential on the
/// Function's managed identity (no secret); <c>ENTRA_API_CLIENT_SECRET</c> is a local-development fallback.
/// </summary>
public sealed class GraphCalendar : ICalendarService
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0/me";
    private const string Select = "id,subject,start,end,webLink,isCancelled,lastModifiedDateTime";
    private static readonly string[] GraphScope = ["https://graph.microsoft.com/Calendars.ReadWrite"];
    private const string ExchangeScope = "api://AzureADTokenExchange/.default";

    private readonly HttpClient _http;
    private readonly string _clientId;
    private readonly string? _clientSecret;
    private readonly TokenCredential? _managedIdentity;

    public GraphCalendar(IConfiguration configuration, IHttpClientFactory httpFactory)
    {
        _http = httpFactory.CreateClient();
        _clientId = configuration["ENTRA_API_CLIENT_ID"] ?? throw new InvalidOperationException("Application setting 'ENTRA_API_CLIENT_ID' is required.");
        _clientSecret = configuration["ENTRA_API_CLIENT_SECRET"];
        if (string.IsNullOrEmpty(_clientSecret))
        {
            _managedIdentity = configuration["AZURE_CLIENT_ID"] is { Length: > 0 } identity
                ? new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(identity))
                : new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
        }
    }

    public async Task<CalendarEvent> CreateAsync(AuthResult user, string subject, DateTimeOffset start, int minutes, CancellationToken ct)
    {
        using var response = await SendAsync(user, HttpMethod.Post, $"{GraphBase}/events?$select={Select}", Body(subject, start, minutes), ct);
        return await ReadEventAsync(response, ct);
    }

    public async Task<CalendarEvent?> UpdateAsync(AuthResult user, string eventId, string subject, DateTimeOffset start, int minutes, CancellationToken ct)
    {
        using var response = await SendAsync(user, HttpMethod.Patch, $"{GraphBase}/events/{Uri.EscapeDataString(eventId)}?$select={Select}", Body(subject, start, minutes), ct, allowNotFound: true);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadEventAsync(response, ct);
    }

    public async Task DeleteAsync(AuthResult user, string eventId, CancellationToken ct)
    {
        using var response = await SendAsync(user, HttpMethod.Delete, $"{GraphBase}/events/{Uri.EscapeDataString(eventId)}", null, ct, allowNotFound: true);
    }

    public async Task<CalendarEvent?> GetAsync(AuthResult user, string eventId, CancellationToken ct)
    {
        using var response = await SendAsync(user, HttpMethod.Get, $"{GraphBase}/events/{Uri.EscapeDataString(eventId)}?$select={Select}", null, ct, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        var found = await ReadEventAsync(response, ct);
        return found.IsCancelled ? null : found;
    }

    public async Task<IReadOnlyList<CalendarEvent>> ListAsync(AuthResult user, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var events = new List<CalendarEvent>();
        string? url = $"{GraphBase}/calendarView?startDateTime={Uri.EscapeDataString(from.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}"
            + $"&endDateTime={Uri.EscapeDataString(to.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}&$select={Select}&$orderby=start/dateTime&$top=100";
        while (url is not null && events.Count < 500)
        {
            using var response = await SendAsync(user, HttpMethod.Get, url, null, ct);
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            foreach (var item in document.RootElement.GetProperty("value").EnumerateArray())
            {
                var parsed = Parse(item);
                if (!parsed.IsCancelled) events.Add(parsed);
            }

            url = document.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }

        return events;
    }

    private static object Body(string subject, DateTimeOffset start, int minutes) => new
    {
        subject,
        start = new { dateTime = start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), timeZone = "UTC" },
        end = new { dateTime = start.UtcDateTime.AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), timeZone = "UTC" },
    };

    private async Task<HttpResponseMessage> SendAsync(AuthResult user, HttpMethod method, string url, object? body, CancellationToken ct, bool allowNotFound = false)
    {
        var token = await GetTokenAsync(user, ct);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
        if (body is not null) request.Content = JsonContent.Create(body);

        var response = await _http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound && await IsMissingEventAsync(response, ct)))
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new CalendarAccessException("Microsoft Graph refused access to the calendar."),
            HttpStatusCode.NotFound =>
                new CalendarAccessException("The user has no Microsoft 365 mailbox or calendar."),
            _ => new CalendarException($"Microsoft Graph returned {(int)status}."),
        };
    }

    private static async Task<bool> IsMissingEventAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var code = document.RootElement.GetProperty("error").GetProperty("code").GetString();
            return code is "ErrorItemNotFound" or "ErrorInvalidIdMalformed" or "itemNotFound";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<string> GetTokenAsync(AuthResult user, CancellationToken ct)
    {
        if (user.AccessToken is null || user.TenantId == Guid.Empty)
        {
            throw new CalendarAccessException("The access token cannot be exchanged for calendar access.");
        }

        TokenCredential credential = _clientSecret is { Length: > 0 }
            ? new OnBehalfOfCredential(user.TenantId.ToString(), _clientId, _clientSecret, user.AccessToken)
            : new OnBehalfOfCredential(user.TenantId.ToString(), _clientId,
                async cancellation => (await _managedIdentity!.GetTokenAsync(new TokenRequestContext([ExchangeScope]), cancellation)).Token,
                user.AccessToken);
        try
        {
            return (await credential.GetTokenAsync(new TokenRequestContext(GraphScope), ct)).Token;
        }
        catch (AuthenticationFailedException ex)
        {
            // Typically AADSTS65001: the user has not consented to calendar access yet.
            throw new CalendarAccessException("Calendar access has not been granted. Sign in again and approve calendar access.", ex);
        }
    }

    private static async Task<CalendarEvent> ReadEventAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Parse(document.RootElement);
    }

    private static CalendarEvent Parse(JsonElement item) => new(
        item.GetProperty("id").GetString()!,
        item.TryGetProperty("webLink", out var link) ? link.GetString() : null,
        Moment(item.GetProperty("start")),
        Moment(item.GetProperty("end")),
        item.TryGetProperty("subject", out var subject) ? subject.GetString() : null,
        item.TryGetProperty("isCancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True,
        item.TryGetProperty("lastModifiedDateTime", out var modified) && modified.ValueKind == JsonValueKind.String
            ? DateTimeOffset.Parse(modified.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : null);

    // Requested with Prefer: outlook.timezone="UTC", so the value is UTC without an offset.
    private static DateTimeOffset Moment(JsonElement value) => new(
        DateTime.SpecifyKind(DateTime.Parse(value.GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.None), DateTimeKind.Utc));
}
