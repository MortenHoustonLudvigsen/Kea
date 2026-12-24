using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kea.Services;

/// <summary>
/// Registers Kea as a Windows mail and calendar app, a Start menu entry,
/// and an optional startup program. Windows still requires the user to
/// choose Kea as the default.
/// </summary>
internal static class MailAppRegistration
{
    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    public static void Apply(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
#if DEBUG
        return;
#else
        if (!TryGetExecutablePath(out var exePath))
        {
            return;
        }

        try
        {
            RegisterCapabilities(exePath);
            RegisterProtocol("mailto", "URL:MailTo Protocol", exePath);
            RegisterProtocol("webcal", "URL:WebCal Protocol", exePath);
            RegisterProtocol("webcals", "URL:WebCal Protocol", exePath);
            RegisterCalendarFile(exePath);
            CreateStartMenuShortcut(exePath);
            SetStartWithWindows(settings.StartWithWindows, exePath);
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception)
        {
            // Registration is best-effort. Kea still runs if Windows refuses a key.
        }
#endif
    }

    public static void SetStartWithWindows(bool enabled)
    {
#if DEBUG
        return;
#else
        if (!TryGetExecutablePath(out var exePath))
        {
            return;
        }

        SetStartWithWindows(enabled, exePath);
#endif
    }

    public static void OpenDefaultAppsSettings()
    {
        var registeredApp = AppIdentity.RegistersWindowsAssociations
            ? AppIdentity.RegisteredAppName
            : "Kea";
        if (!TryStartSettings("ms-settings:defaultapps?registeredAppUser=" + registeredApp))
        {
            TryStartSettings("ms-settings:defaultapps");
        }
    }

    private static bool TryStartSettings(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void RegisterCapabilities(string exePath)
    {
        var capabilitiesPath = @"Software\" + AppIdentity.RegisteredAppName + @"\Capabilities";
        using (var capabilities = Registry.CurrentUser.CreateSubKey(capabilitiesPath))
        {
            capabilities?.SetValue("ApplicationName", AppIdentity.DisplayName);
            capabilities?.SetValue(
                "ApplicationDescription",
                "Gmail and Google Calendar in a Windows window.");
            capabilities?.SetValue("ApplicationIcon", exePath + ",0");
        }

        using (var urls = Registry.CurrentUser.CreateSubKey(capabilitiesPath + @"\URLAssociations"))
        {
            urls?.SetValue("mailto", AppIdentity.ProgIdPrefix + ".Url.mailto");
            urls?.SetValue("webcal", AppIdentity.ProgIdPrefix + ".Url.webcal");
            urls?.SetValue("webcals", AppIdentity.ProgIdPrefix + ".Url.webcals");
        }

        using (var files = Registry.CurrentUser.CreateSubKey(capabilitiesPath + @"\FileAssociations"))
        {
            files?.SetValue(".ics", AppIdentity.ProgIdPrefix + ".File.ics");
        }

        using var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        registered?.SetValue(AppIdentity.RegisteredAppName, capabilitiesPath);

        using var mailClient = Registry.CurrentUser.CreateSubKey(@"Software\Clients\Mail\" + AppIdentity.DisplayName);
        mailClient?.SetValue(null, AppIdentity.DisplayName);
        using var mailCommand = Registry.CurrentUser.CreateSubKey(
            @"Software\Clients\Mail\" + AppIdentity.DisplayName + @"\shell\open\command");
        mailCommand?.SetValue(null, Quote(exePath));
        using var mailProtocol = Registry.CurrentUser.CreateSubKey(
            @"Software\Clients\Mail\" + AppIdentity.DisplayName + @"\Protocols\mailto\shell\open\command");
        mailProtocol?.SetValue(null, Quote(exePath) + " \"%1\"");
    }

    private static void RegisterProtocol(string scheme, string description, string exePath)
    {
        var progId = AppIdentity.ProgIdPrefix + ".Url." + scheme;
        using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId))
        {
            prog?.SetValue(null, description);
            prog?.SetValue("URL Protocol", string.Empty);
        }

        using (var icon = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId + @"\DefaultIcon"))
        {
            icon?.SetValue(null, exePath + ",0");
        }

        using (var command = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId + @"\shell\open\command"))
        {
            command?.SetValue(null, Quote(exePath) + " \"%1\"");
        }

        using var openWith = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + scheme + @"\OpenWithProgids");
        openWith?.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
    }

    private static void RegisterCalendarFile(string exePath)
    {
        var progId = AppIdentity.ProgIdPrefix + ".File.ics";
        using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId))
        {
            prog?.SetValue(null, "iCalendar file");
        }

        using (var icon = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId + @"\DefaultIcon"))
        {
            icon?.SetValue(null, exePath + ",0");
        }

        using (var command = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId + @"\shell\open\command"))
        {
            command?.SetValue(null, Quote(exePath) + " \"%1\"");
        }

        using var openWith = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.ics\OpenWithProgids");
        openWith?.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
    }

    private static void CreateStartMenuShortcut(string exePath)
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programs))
        {
            return;
        }

        Directory.CreateDirectory(programs);
        var shortcutPath = Path.Combine(programs, AppIdentity.DisplayName + ".lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return;
        }

        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null)
        {
            return;
        }

        var shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = exePath;
        shortcut.WorkingDirectory = Path.GetDirectoryName(exePath);
        shortcut.WindowStyle = 1;
        shortcut.Description = AppIdentity.DisplayName;
        shortcut.IconLocation = exePath + ",0";
        shortcut.Save();
    }

    private static void SetStartWithWindows(bool enabled, string exePath)
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (run is null)
        {
            return;
        }

        if (enabled)
        {
            run.SetValue(AppIdentity.DisplayName, Quote(exePath));
        }
        else if (run.GetValue(AppIdentity.DisplayName) is not null)
        {
            run.DeleteValue(AppIdentity.DisplayName, throwOnMissingValue: false);
        }
    }

    private static bool TryGetExecutablePath(out string exePath)
    {
        exePath = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        exePath = Path.GetFullPath(exePath);
        return string.Equals(Path.GetFileName(exePath), "Kea.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string Quote(string path) => "\"" + path + "\"";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
