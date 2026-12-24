using System.IO;
using System.Text;

namespace Kea.Services;

public enum LaunchRequestKind
{
    Mailto,
    Calendar
}

/// <summary>
/// A mailto, webcal, or calendar-file request that should open in the running Kea window.
/// </summary>
public sealed class LaunchRequest
{
    private LaunchRequest(LaunchRequestKind kind, string value)
    {
        Kind = kind;
        Value = value;
    }

    public LaunchRequestKind Kind { get; }

    public string Value { get; }

    public static LaunchRequest Mailto(string uri) => new(LaunchRequestKind.Mailto, uri);

    public static LaunchRequest Calendar(string uri) => new(LaunchRequestKind.Calendar, uri);

    public static LaunchRequest? FromArguments(IEnumerable<string>? arguments)
    {
        if (arguments is null)
        {
            return null;
        }

        foreach (var argument in arguments)
        {
            var request = FromArgument(argument);
            if (request is not null)
            {
                return request;
            }
        }

        return null;
    }

    public static LaunchRequest? FromArgument(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return null;
        }

        var text = argument.Trim().Trim('"');
        if (text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return Mailto(text);
        }

        if (TryCalendarUri(text, out var calendarUri))
        {
            return Calendar(calendarUri);
        }

        return null;
    }

    public static bool IsMailto(string? uriString) =>
        !string.IsNullOrWhiteSpace(uriString) &&
        uriString.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    public static bool IsCalendarLink(string? uriString) =>
        TryCalendarUri(uriString, out _);

    public static void WritePending(LaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(AppIdentity.DataDirectory);
        var tempPath = AppIdentity.PendingLaunchPath + ".tmp";
        File.WriteAllText(tempPath, request.Kind + "\n" + request.Value, Encoding.UTF8);
        File.Copy(tempPath, AppIdentity.PendingLaunchPath, overwrite: true);
        File.Delete(tempPath);
    }

    public static LaunchRequest? TakePending()
    {
        var path = AppIdentity.PendingLaunchPath;
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            File.Delete(path);
            if (lines.Length < 2)
            {
                return FromArgument(lines.FirstOrDefault());
            }

            if (lines[0].Equals(nameof(LaunchRequestKind.Mailto), StringComparison.OrdinalIgnoreCase))
            {
                return FromArgument(lines[1]) ?? Mailto(lines[1]);
            }

            if (lines[0].Equals(nameof(LaunchRequestKind.Calendar), StringComparison.OrdinalIgnoreCase))
            {
                return FromArgument(lines[1]) ?? Calendar(lines[1]);
            }

            return FromArgument(lines[1]);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool TryCalendarUri(string? text, out string calendarUri)
    {
        calendarUri = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim().Trim('"');
        if (value.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            calendarUri = "https://" + value["webcal://".Length..];
            return true;
        }

        if (value.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            calendarUri = "https://" + value["webcals://".Length..];
            return true;
        }

        if (value.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(value) || Uri.TryCreate(value, UriKind.Absolute, out _)))
        {
            calendarUri = value;
            return true;
        }

        return false;
    }
}
