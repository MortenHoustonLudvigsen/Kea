using System.IO;

namespace Kea.Services;

/// <summary>
/// Debug builds use a separate instance name and data folder so they can run
/// beside the installed Kea without closing it or sharing its files.
/// </summary>
internal static class AppIdentity
{
#if DEBUG
    public const string DataFolderName = "Kea-Debug";
    public const string MutexName = @"Local\Kea.Debug.SingleInstance";
    public const string ActivateEventName = @"Local\Kea.Debug.Activate";
    public const string DisplayName = "Kea Debug";
    public const string RegisteredAppName = "KeaDebug";
    public const string ProgIdPrefix = "KeaDebug";
    public const bool RegistersWindowsAssociations = false;
#else
    public const string DataFolderName = "Kea";
    public const string MutexName = @"Local\Kea.SingleInstance";
    public const string ActivateEventName = @"Local\Kea.Activate";
    public const string DisplayName = "Kea";
    public const string RegisteredAppName = "Kea";
    public const string ProgIdPrefix = "Kea";
    public const bool RegistersWindowsAssociations = true;
#endif

    public static string DataDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DataFolderName);

    public static string PendingLaunchPath => Path.Combine(DataDirectory, "pending-launch.txt");
}
