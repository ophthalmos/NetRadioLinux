using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NetRadioLinux;

/// <summary>Update-Prüfung über netradiolinux.xml auf www.netradio.info (Vorbild: BtnUpdate_Click der Windows-Fassung,
/// gleiches Format wie netradio.xml: &lt;netradio&gt;&lt;version/&gt;&lt;url64/&gt;&lt;/netradio&gt;).</summary>
internal static class UpdateCheck
{
    private const string XmlUrl = "https://www.netradio.info/download/netradiolinux.xml";
    private static readonly HttpClient Http = CreateClient();

    /// <summary>Version und Download-Adresse aus der XML-Datei.</summary>
    public sealed record Info(Version Version, string? DownloadUrl);

    /// <summary>Läuft das installierte Debian-Paket? (Das RPM-Paket nutzt denselben Ordner, steht aber nicht in der dpkg-Datenbank.)</summary>
    public static bool IsDebianPackage { get; } =
        AppContext.BaseDirectory.StartsWith("/opt/netradio/", StringComparison.Ordinal) && File.Exists("/var/lib/dpkg/info/netradio.list");

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Liest die Update-Datei; null, wenn sie keine Versionsangabe enthält. Netzwerk- und XML-Fehler werden weitergereicht.</summary>
    public static async Task<Info?> FetchAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await Http.GetAsync(XmlUrl, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var doc = await XDocument.LoadAsync(stream, LoadOptions.None, timeout.Token); // aus dem Datenstrom, damit das BOM keine Rolle spielt
        if (doc.Element("netradio") is not { } root || !Version.TryParse(root.Element("version")?.Value.Trim(), out var parsed)) { return null; }
        var version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0)); // „0.1.0“ gleich 0.1.0.0 der Assembly
        var url = root.Element("url64")?.Value.Trim();
        return new Info(version, WebUrl.IsWebUrl(url) ? url : null); // nur http/https aus der Datei öffnen
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // Zeitlimit je Anfrage über CancellationToken
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"NetRadio/{CurrentVersion.ToString(3)} (Linux)");
        return client;
    }
}
