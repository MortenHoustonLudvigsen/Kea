using System.Text;

namespace Kea.Services;

/// <summary>
/// Turns a mailto: link into a Gmail compose URL.
/// </summary>
public static class MailtoCompose
{
    public static string ToGmailComposeUrl(string mailtoUri, string? accountEmail)
    {
        Parse(mailtoUri, out var to, out var cc, out var bcc, out var subject, out var body);

        var query = new StringBuilder("https://mail.google.com/mail/?view=cm&fs=1&tf=1");
        if (!string.IsNullOrWhiteSpace(accountEmail))
        {
            query.Append("&authuser=").Append(Uri.EscapeDataString(accountEmail.Trim()));
        }

        Append(query, "to", to);
        Append(query, "cc", cc);
        Append(query, "bcc", bcc);
        Append(query, "su", subject);
        Append(query, "body", body);
        return query.ToString();
    }

    public static void Parse(
        string? mailtoUri,
        out string to,
        out string cc,
        out string bcc,
        out string subject,
        out string body)
    {
        to = string.Empty;
        cc = string.Empty;
        bcc = string.Empty;
        subject = string.Empty;
        body = string.Empty;

        if (string.IsNullOrWhiteSpace(mailtoUri))
        {
            return;
        }

        var text = mailtoUri.Trim();
        if (text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["mailto:".Length..];
        }

        var queryIndex = text.IndexOf('?');
        var addressPart = queryIndex >= 0 ? text[..queryIndex] : text;
        var queryPart = queryIndex >= 0 ? text[(queryIndex + 1)..] : string.Empty;

        to = DecodeMailto(addressPart);
        foreach (var pair in queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = separator >= 0 ? pair[..separator] : pair;
            var value = separator >= 0 ? pair[(separator + 1)..] : string.Empty;
            key = DecodeMailto(key);
            value = DecodeMailto(value);

            if (key.Equals("to", StringComparison.OrdinalIgnoreCase))
            {
                to = JoinAddresses(to, value);
            }
            else if (key.Equals("cc", StringComparison.OrdinalIgnoreCase))
            {
                cc = JoinAddresses(cc, value);
            }
            else if (key.Equals("bcc", StringComparison.OrdinalIgnoreCase))
            {
                bcc = JoinAddresses(bcc, value);
            }
            else if (key.Equals("subject", StringComparison.OrdinalIgnoreCase))
            {
                subject = value;
            }
            else if (key.Equals("body", StringComparison.OrdinalIgnoreCase))
            {
                body = value;
            }
        }
    }

    private static void Append(StringBuilder query, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        query.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
    }

    private static string JoinAddresses(string existing, string extra)
    {
        if (string.IsNullOrWhiteSpace(existing))
        {
            return extra;
        }

        if (string.IsNullOrWhiteSpace(extra))
        {
            return existing;
        }

        return existing.TrimEnd(',') + "," + extra.TrimStart(',');
    }

    private static string DecodeMailto(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        try
        {
            return Uri.UnescapeDataString(value.Replace("+", "%2B", StringComparison.Ordinal));
        }
        catch (UriFormatException)
        {
            return value;
        }
    }
}
