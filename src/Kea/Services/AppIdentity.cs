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
#else
    public const string DataFolderName = "Kea";
    public const string MutexName = @"Local\Kea.SingleInstance";
    public const string ActivateEventName = @"Local\Kea.Activate";
#endif
}
