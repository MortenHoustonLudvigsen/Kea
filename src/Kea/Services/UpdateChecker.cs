using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kea.Services;

/// <summary>
/// Checks GitHub Releases for a newer Kea installer and downloads it on request.
/// </summary>
public sealed class UpdateChecker
{
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/MortenHoustonLudvigsen/Kea/releases/latest";

    public const string ReleasesPageUrl =
        "https://github.com/MortenHoustonLudvigsen/Kea/releases";

    private static readonly HttpClient Http = CreateClient();

    public Version CurrentVersion { get; } = ReadCurrentVersion();

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return UpdateCheckResult.Unavailable(
                "Kea could not read the GitHub release feed. Publish a public release with KeaSetup.exe, then try again.");
        }

        if (!response.IsSuccessStatusCode)
        {
            return UpdateCheckResult.Unavailable(
                $"Kea could not check for updates ({(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
        {
            return UpdateCheckResult.Unavailable("The latest GitHub release did not include a version tag.");
        }

        if (!TryParseVersion(release.TagName, out var latest))
        {
            return UpdateCheckResult.Unavailable($"The latest GitHub release tag '{release.TagName}' is not a version number.");
        }

        var installer = release.Assets?.FirstOrDefault(asset =>
            asset.Name.Equals("KeaSetup.exe", StringComparison.OrdinalIgnoreCase));

        var info = new UpdateInfo(
            latest,
            release.TagName,
            string.IsNullOrWhiteSpace(release.HtmlUrl) ? ReleasesPageUrl : release.HtmlUrl,
            installer?.BrowserDownloadUrl);

        if (latest <= CurrentVersion)
        {
            return UpdateCheckResult.Current(info);
        }

        return UpdateCheckResult.Available(info);
    }

    public async Task<string> DownloadInstallerAsync(
        UpdateInfo update,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
        {
            throw new InvalidOperationException("The latest release does not include KeaSetup.exe.");
        }

        progress?.Report("Downloading update…");
        using var response = await Http.GetAsync(update.InstallerUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var folder = Path.Combine(Path.GetTempPath(), "Kea", "updates");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "KeaSetup.exe");

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = File.Create(path))
        {
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }

        if (!LooksLikeWindowsExecutable(path))
        {
            File.Delete(path);
            throw new InvalidOperationException("The downloaded update was not a Windows installer.");
        }

        return path;
    }

    public static void LaunchInstaller(string installerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installerPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = true
        });
    }

    public static void OpenReleasePage(string? url = null)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(url) ? ReleasesPageUrl : url,
            UseShellExecute = true
        });
    }

    internal static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            text = text[..plus];
        }

        return Version.TryParse(text, out version!);
    }

    private static Version ReadCurrentVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(informational, out var parsed))
        {
            return parsed;
        }

        return assembly.GetName().Version ?? new Version(1, 0, 0);
    }

    private static bool LooksLikeWindowsExecutable(string path)
    {
        using var stream = File.OpenRead(path);
        return stream.Length > 2 && stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Kea", ReadCurrentVersion().ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }
    }
}

public sealed class UpdateInfo
{
    public UpdateInfo(Version version, string tag, string releaseUrl, string? installerUrl)
    {
        Version = version;
        Tag = tag;
        ReleaseUrl = releaseUrl;
        InstallerUrl = installerUrl;
    }

    public Version Version { get; }

    public string Tag { get; }

    public string ReleaseUrl { get; }

    public string? InstallerUrl { get; }
}

public sealed class UpdateCheckResult
{
    private UpdateCheckResult(UpdateCheckStatus status, UpdateInfo? update, string? message)
    {
        Status = status;
        Update = update;
        Message = message;
    }

    public UpdateCheckStatus Status { get; }

    public UpdateInfo? Update { get; }

    public string? Message { get; }

    public static UpdateCheckResult Available(UpdateInfo update) =>
        new(UpdateCheckStatus.Available, update, null);

    public static UpdateCheckResult Current(UpdateInfo update) =>
        new(UpdateCheckStatus.Current, update, null);

    public static UpdateCheckResult Unavailable(string message) =>
        new(UpdateCheckStatus.Unavailable, null, message);
}

public enum UpdateCheckStatus
{
    Available,
    Current,
    Unavailable
}
