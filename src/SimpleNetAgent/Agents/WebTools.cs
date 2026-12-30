using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleNetAgent.Agents;

/// <param name="Title">Empty when the page has none.</param>
/// <param name="Complete">False when only the start of a very large page was read.</param>
public sealed record WebPage(string Title, string Text, bool Complete);

/// <summary>Tools that use the internet. Failures come back as text, so the model can explain them or try something else.</summary>
public sealed partial class WebTools(IConfiguration configuration) : IDisposable
{
    private const int MaxPageBytes = 2_000_000;
    private const int MaxPageCharacters = 12_000;

    private readonly HttpClient _http = PublicNetwork.CreateClient();
    private readonly string? _searchKey = configuration["Tools:BraveApiKey"];

    public bool CanSearch => !string.IsNullOrWhiteSpace(_searchKey);

    [Description("Gets the current weather and a forecast of up to 7 days for a place.")]
    public Task<string> WeatherAsync([Description("City, for example Da Nang")] string place, CancellationToken ct) => TryAsync(async () =>
    {
        using var search = await GetJsonAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&name={Uri.EscapeDataString(place)}", ct);
        if (!search.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            return $"No place called '{place}' was found.";
        var found = results[0];
        var (latitude, longitude) = (found.GetProperty("latitude").GetDouble(), found.GetProperty("longitude").GetDouble());

        using var forecast = await GetJsonAsync(string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&timezone=auto&current=temperature_2m,wind_speed_10m,weather_code&daily=weather_code,temperature_2m_min,temperature_2m_max,precipitation_probability_max"), ct);
        var now = forecast.RootElement.GetProperty("current");
        var daily = forecast.RootElement.GetProperty("daily");
        var country = found.TryGetProperty("country", out var c) ? ", " + c.GetString() : "";

        var text = new StringBuilder($"{found.GetProperty("name").GetString()}{country}\n");
        text.Append($"Now: {now.GetProperty("temperature_2m")} °C, {Sky(now.GetProperty("weather_code"))}, wind {now.GetProperty("wind_speed_10m")} km/h\n");
        for (var day = 0; day < daily.GetProperty("time").GetArrayLength(); day++)
            text.Append($"{Daily("time", day)}: {Daily("temperature_2m_min", day)} to {Daily("temperature_2m_max", day)} °C, {Sky(Daily("weather_code", day))}, chance of rain {Daily("precipitation_probability_max", day)}%\n");
        return text.Append("Weather data by Open-Meteo.com (https://open-meteo.com/)").ToString();

        JsonElement Daily(string name, int day) => daily.GetProperty(name)[day];
    }, ct);

    [Description("Searches the web and returns titles, addresses and short descriptions.")]
    public Task<string> SearchAsync([Description("What to search for")] string query, CancellationToken ct) => TryAsync(async () =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.search.brave.com/res/v1/web/search?count=6&q={Uri.EscapeDataString(query)}");
        request.Headers.Add("X-Subscription-Token", _searchKey);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.TryGetProperty("web", out var web) || web.GetProperty("results").GetArrayLength() == 0)
            return "Nothing was found.";
        return string.Join("\n\n", web.GetProperty("results").EnumerateArray().Select(r =>
            $"{ToText(Get(r, "title"))}\n{Get(r, "url")}\n{ToText(Get(r, "description"))}"));

        static string Get(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
    }, ct);

    [Description("Reads the text of a public web page.")]
    public Task<string> ReadPageAsync([Description("Full address, starting with https://")] string address, CancellationToken ct) => TryAsync(async () =>
    {
        var page = await FetchPageAsync(address, ct);
        var text = page.Title.Length == 0 ? page.Text : $"Page title: {page.Title}\n{page.Text}";
        return page.Complete && text.Length <= MaxPageCharacters ? text
            : text[..Math.Min(text.Length, MaxPageCharacters)] + "\n[The page continues, but only the start is shown.]";
    }, ct);

    /// <summary>Reads a page to keep it as a document. Throws <see cref="FormatException"/>, with a message for people, when it cannot.</summary>
    public async Task<WebPage> ImportPageAsync(string address, CancellationToken ct)
    {
        try
        {
            var page = await FetchPageAsync(address, ct);
            return page.Complete ? page : throw new FormatException($"The page is larger than {MaxPageBytes / 1_000_000} MB.");
        }
        catch (Exception ex) when (ex is not FormatException && Explain(ex, ct) is { } reason)
        {
            throw new FormatException(reason, ex);
        }
    }

    private async Task<WebPage> FetchPageAsync(string address, CancellationToken ct)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new FormatException("The address must start with http:// or https://.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); // HttpClient's own limit ends with the headers.
        timeout.CancelAfter(_http.Timeout);
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!type.StartsWith("text/", StringComparison.Ordinal) && type is not ("application/json" or "application/xhtml+xml" or "application/xml"))
            throw new FormatException($"This is not a text page but '{type}'.");

        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[MaxPageBytes + 1]; // One more than allowed, to notice larger pages.
        var length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token);
        var raw = PageEncoding(response.Content.Headers.ContentType?.CharSet).GetString(buffer, 0, Math.Min(length, MaxPageBytes));
        var complete = length <= MaxPageBytes;
        return type.Contains("html", StringComparison.Ordinal) ? new(TitleOf(raw), ToText(raw), complete) : new("", raw.Trim(), complete);
    }

    internal static string PageToText(string html)
    {
        var title = TitleOf(html);
        return title.Length == 0 ? ToText(html) : $"Page title: {title}\n{ToText(html)}";
    }

    private static string TitleOf(string html) => Title().Match(html) is { Success: true } title ? ToText(title.Groups[1].Value) : "";

    internal static string ToText(string html)
    {
        var text = Hidden().Replace(html, " ");
        text = Blanks().Replace(text, " "); // Line breaks in the source mean nothing in HTML.
        text = BlockEnd().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, ""));
        return Lines().Replace(text, "\n").Trim();
    }

    private static Encoding PageEncoding(string? name)
    {
        try { return string.IsNullOrEmpty(name) ? Encoding.UTF8 : Encoding.GetEncoding(name.Trim('"')); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }

    private async Task<JsonDocument> GetJsonAsync(string address, CancellationToken ct) =>
        JsonDocument.Parse(await _http.GetStringAsync(address, ct));

    private static async Task<string> TryAsync(Func<Task<string>> action, CancellationToken ct)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (Explain(ex, ct) is { } reason)
        {
            return reason;
        }
    }

    /// <summary>What to tell people and models about a failure, or null when it is a bug or the user stopped.</summary>
    private static string? Explain(Exception ex, CancellationToken ct) => ex switch
    {
        FormatException => ex.Message,
        HttpRequestException { StatusCode: { } status } => $"The website answered with error {(int)status}.",
        HttpRequestException or IOException => $"The website could not be reached. {ex.Message}",
        OperationCanceledException when !ct.IsCancellationRequested => "The website took too long to answer.",
        _ => null,
    };

    /// <summary>WMO weather codes, as Open-Meteo reports them.</summary>
    private static string Sky(JsonElement code) => code.ValueKind != JsonValueKind.Number ? "unknown" : code.GetInt32() switch
    {
        0 => "clear",
        1 or 2 => "partly cloudy",
        3 => "overcast",
        45 or 48 => "fog",
        >= 51 and <= 57 => "drizzle",
        >= 61 and <= 67 => "rain",
        >= 71 and <= 77 => "snow",
        >= 80 and <= 82 => "rain showers",
        85 or 86 => "snow showers",
        >= 95 => "thunderstorm",
        _ => "unknown",
    };

    public void Dispose() => _http.Dispose();

    // NonBacktracking keeps the time linear, whatever a page contains.
    private const RegexOptions Safe = RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.Singleline;

    [GeneratedRegex(@"<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>|<noscript\b.*?</noscript\s*>|<svg\b.*?</svg\s*>|<head\b.*?</head\s*>", Safe)]
    private static partial Regex Hidden();
    [GeneratedRegex(@"<br\s*/?>|</(p|div|li|tr|h[1-6]|section|article|ul|ol|table)\s*>", Safe)]
    private static partial Regex BlockEnd();
    [GeneratedRegex(@"<title\b[^>]*>(.*?)</title\s*>", Safe)]
    private static partial Regex Title();
    [GeneratedRegex("<[^>]*>", Safe)]
    private static partial Regex Tag();
    [GeneratedRegex(@"\s+", Safe)]
    private static partial Regex Blanks();
    [GeneratedRegex(@"\s*\n\s*", Safe)]
    private static partial Regex Lines();
}
