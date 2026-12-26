using System.Text.Json.Serialization;

namespace Kea.Models;

public enum AccountKind
{
    Gmail,
    Website
}

public sealed class Account
{
    public Guid Id { get; set; }

    // Existing saved accounts have no kind and remain Gmail accounts.
    public AccountKind Kind { get; set; } = AccountKind.Gmail;

    public string? Url { get; set; }

    public string DisplayName { get; set; } = "Account";

    public string? Email { get; set; }

    public string Color { get; set; } = "#4C8BF5";

    [JsonIgnore]
    public bool IsWebsite => Kind == AccountKind.Website;

    [JsonIgnore]
    public string AccountName =>
        IsWebsite
            ? DisplayName
            : !string.IsNullOrWhiteSpace(Email) ? Email.Trim() : DisplayName;

    public DateTime CreatedUtc { get; set; }
}
