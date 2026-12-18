using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace NetRadioLinux;

/// <summary>Ein Suchergebnis von radio-browser.info. Alle Felder sind fremde Daten: Jeder kann dort Sender eintragen.</summary>
public sealed class RadioStation
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("homepage")] public string Homepage { get; set; } = string.Empty;
    [JsonPropertyName("favicon")] public string Favicon { get; set; } = string.Empty;
    [JsonPropertyName("countrycode")] public string CountryCode { get; set; } = string.Empty;
    [JsonPropertyName("language")] public string Language { get; set; } = string.Empty;
    [JsonPropertyName("votes")] public int Votes { get; set; }
    [JsonPropertyName("codec")] public string Codec { get; set; } = string.Empty;
    [JsonPropertyName("bitrate")] public int Bitrate { get; set; }

    /// <summary>Name ohne Zeilenumbrüche und überzählige Leerzeichen (manche Einträge enthalten beides).</summary>
    public string DisplayName => string.Join(' ', Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>Sendersuche über die offene Datenbank radio-browser.info (Vorbild: frmBrowser.cs der Windows-Fassung).</summary>
internal static class RadioBrowser
{
    private static readonly string[] FallbackServers = ["de1.api.radio-browser.info", "at1.api.radio-browser.info", "nl1.api.radio-browser.info"];
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = CreateClient();

    /// <summary>Wird während der Suche mit dem gerade angefragten Server aufgerufen (für die Statusanzeige).</summary>
    public delegate void ProgressHandler(string server);

    /// <summary>Sucht Sender nach Namen. Die Server werden nacheinander versucht; erst wenn alle scheitern, wird der letzte
    /// Fehler geworfen. Eine leere Liste heißt: nichts gefunden.</summary>
    public static async Task<List<RadioStation>> SearchAsync(string name, ProgressHandler? progress, CancellationToken cancel)
    {
        var servers = (await GetServersAsync(cancel)).Concat(FallbackServers).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Exception? lastError = null;
        foreach (var server in servers)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(server);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(ServerTimeout);
                var url = $"https://{server}/json/stations/search?name={Uri.EscapeDataString(name)}";
                var stations = await Http.GetFromJsonAsync<List<RadioStation>>(url, timeout.Token) ?? [];
                return [.. stations.Where(s => s.DisplayName.Length > 0)];
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                lastError = new TimeoutException($"{server} did not respond.");
                Log.Write($"Sendersuche: {server} antwortet nicht");
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or IOException)
            {
                lastError = ex;
                Log.Write($"Sendersuche: {server}: {ex.Message}");
            }
        }
        throw lastError ?? new HttpRequestException("No radio-browser.info server is available.");
    }

    /// <summary>Lädt ein Sendersymbol (nur http/https, höchstens 1 MB); null, wenn es fehlt oder nicht geladen werden kann.</summary>
    public static async Task<byte[]?> LoadFaviconAsync(string url, CancellationToken cancel)
    {
        if (!WebUrl.IsWebUrl(url)) { return null; } // keine file:- oder Netzwerkpfade aus fremden Daten
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(ServerTimeout);
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 1_000_000) { return null; }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > 1_000_000) { return null; }
            }
            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { return null; }
    }

    /// <summary>Aktuelle Serverliste in zufälliger Reihenfolge (verteilt die Last, wie von radio-browser.info empfohlen).
    /// Die Windows-Fassung wählt per Ping den schnellsten Server; unter Linux braucht Ping dafür Sonderrechte oder ein
    /// externes Programm, deshalb hier ohne Ping – ein langsamer Server wird nach dem Zeitlimit übersprungen.</summary>
    private static async Task<IEnumerable<string>> GetServersAsync(CancellationToken cancel)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var servers = await Http.GetFromJsonAsync<List<ServerEntry>>("https://all.api.radio-browser.info/json/servers", timeout.Token) ?? [];
            return servers.Select(s => s.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderBy(_ => Random.Shared.Next()).ToList()!;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or IOException or OperationCanceledException)
        {
            if (cancel.IsCancellationRequested) { throw; }
            Log.Write("Sendersuche: Serverliste nicht abrufbar: " + ex.Message);
            return [];
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // Zeitlimits je Anfrage über CancellationToken
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"NetRadio/{version?.ToString(3) ?? "1.0"}"); // radio-browser.info bittet um einen sprechenden User-Agent
        return client;
    }

    private sealed class ServerEntry
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
    }
}

/// <summary>Prüfung von Adressen aus fremden Quellen (Vorbild: Utilities.IsWebUrl/WithWebScheme der Windows-Fassung).</summary>
internal static class WebUrl
{
    public static bool IsWebUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Ergänzt „http://“ bei Adressen ohne Schema wie „www.sender.de“. Alles mit eigenem Schema oder Pfad bleibt
    /// unverändert, damit <see cref="IsWebUrl"/> es weiterhin ablehnt.</summary>
    public static string WithWebScheme(string url) => string.IsNullOrWhiteSpace(url) || Uri.TryCreate(url, UriKind.Absolute, out _) ? url : "http://" + url.Trim();
}
