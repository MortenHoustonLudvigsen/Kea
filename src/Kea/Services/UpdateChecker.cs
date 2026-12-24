using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kea.Services;

/// <summary>
/// Checks GitHub Releases for a newer Kea.exe and applies it on request.
/// </summary>
public sealed class UpdateChecker
{
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/MortenHoustonLudvigsen/Kea/releases/latest";

    public const string ReleasesPageUrl =
        "https://github.com/MortenHoustonLudvigsen/Kea/releases";

    public const string ReleaseAssetName = "Kea.exe";

    private static readonly HttpClient Http = CreateClient();

    public Version CurrentVersion { get; } = ReadCurrentVersion();

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return UpdateCheckResult.Unavailable(
                "Kea could not read the GitHub release feed. Publish a public release with Kea.exe, then try again.");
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

        var asset = release.Assets?.FirstOrDefault(item =>
            item.Name.Equals(ReleaseAssetName, StringComparison.OrdinalIgnoreCase));

        var info = new UpdateInfo(
            latest,
            release.TagName,
            string.IsNullOrWhiteSpace(release.HtmlUrl) ? ReleasesPageUrl : release.HtmlUrl,
            asset?.BrowserDownloadUrl);

        if (latest <= CurrentVersion)
        {
            return UpdateCheckResult.Current(info);
        }

        return UpdateCheckResult.Available(info);
    }

    public async Task<string> DownloadUpdateAsync(
        UpdateInfo update,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            throw new InvalidOperationException("The latest release does not include Kea.exe.");
        }

        progress?.Report("Downloading update…");
        using var response = await Http.GetAsync(update.DownloadUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var path = GetDownloadPath(update);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partialPath = path + ".partial";

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = File.Create(partialPath))
        {
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }

        if (!LooksLikeWindowsExecutable(partialPath))
        {
            File.Delete(partialPath);
            throw new InvalidOperationException("The downloaded update was not a Windows program.");
        }

        File.Move(partialPath, path, overwrite: true);
        PruneDownloadedUpdates(path);
        return path;
    }

    public string? TryGetDownloadedUpdate(UpdateInfo update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var path = GetDownloadPath(update);
        if (!File.Exists(path) || !LooksLikeWindowsExecutable(path))
        {
            return null;
        }

        PruneDownloadedUpdates(path);
        return path;
    }

    public void PruneDownloadedUpdates(string? keepPath = null)
    {
        var folder = GetUpdateFolder();
        if (!Directory.Exists(folder))
        {
            return;
        }

        var keepFullPath = string.IsNullOrWhiteSpace(keepPath) ? null : Path.GetFullPath(keepPath);
        foreach (var file in Directory.EnumerateFiles(folder, "Kea-*.exe*"))
        {
            if (keepFullPath is not null &&
                string.Equals(Path.GetFullPath(file), keepFullPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch (Exception)
            {
                // A locked leftover can be removed on the next check.
            }
        }
    }

    private static string GetUpdateFolder() =>
        Path.Combine(Path.GetTempPath(), AppIdentity.DataFolderName, "updates");

    private static string GetDownloadPath(UpdateInfo update) =>
        Path.Combine(GetUpdateFolder(), $"Kea-{update.Version}.exe");

    public static void StartReplaceAndRestart(string downloadedExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadedExePath);
        if (!File.Exists(downloadedExePath))
        {
            throw new FileNotFoundException("The downloaded update was not found.", downloadedExePath);
        }

        var targetPath = GetRunningExecutablePath();
        var sourcePath = Path.GetFullPath(downloadedExePath);
        if (string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The downloaded update is already the running Kea.exe.");
        }

        var helperFolder = Path.Combine(Path.GetTempPath(), AppIdentity.DataFolderName, "updates");
        Directory.CreateDirectory(helperFolder);
        var helperPath = Path.Combine(helperFolder, $"apply-update-{Environment.ProcessId}.cmd");
        File.WriteAllText(helperPath, ReplaceHelperScript, Encoding.ASCII);

        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add(helperPath);
        start.ArgumentList.Add(targetPath);
        start.ArgumentList.Add(sourcePath);
        start.ArgumentList.Add(Environment.ProcessId.ToString());

        if (Process.Start(start) is null)
        {
            throw new InvalidOperationException("Kea could not start the update helper.");
        }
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

    internal static string GetRunningExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new InvalidOperationException("Kea could not find the running program file.");
        }

        if (!string.Equals(Path.GetFileName(path), ReleaseAssetName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Kea can install an update only when it is running from Kea.exe.");
        }

        return Path.GetFullPath(path);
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
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Kea", ReadCurrentVersion().ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    // Waits for this Kea process to exit, replaces the running exe, then starts the new one.
    // User data stays in %LOCALAPPDATA%\Kea because only the program file is replaced.
    private const string ReplaceHelperScript =
        """
        @echo off
        setlocal EnableExtensions
        set "TARGET=%~1"
        set "SOURCE=%~2"
        set "WAITPID=%~3"
        set /a TRIES=0

        :wait
        tasklist /NH /FI "PID eq %WAITPID%" | find /I "Kea.exe" >nul
        if not errorlevel 1 (
          timeout /t 1 /nobreak >nul
          goto wait
        )

        :copy
        set /a TRIES+=1
        copy /Y "%SOURCE%" "%TARGET%" >nul
        if errorlevel 1 (
          if %TRIES% LSS 45 (
            timeout /t 1 /nobreak >nul
            goto copy
          )
          start "" "%TARGET%"
          goto cleanup
        )

        start "" "%TARGET%"
        del /F /Q "%SOURCE%" >nul 2>&1
        goto cleanup

        :cleanup
        del /F /Q "%~f0" >nul 2>&1
        """;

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
    public UpdateInfo(Version version, string tag, string releaseUrl, string? downloadUrl)
    {
        Version = version;
        Tag = tag;
        ReleaseUrl = releaseUrl;
        DownloadUrl = downloadUrl;
    }

    public Version Version { get; }

    public string Tag { get; }

    public string ReleaseUrl { get; }

    public string? DownloadUrl { get; }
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
