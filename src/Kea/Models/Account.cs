namespace Kea.Models;

public sealed class Account
{
    public Guid Id { get; set; }

    public string DisplayName { get; set; } = "Account";

    public string? Email { get; set; }

    public string Color { get; set; } = "#4C8BF5";

    [System.Text.Json.Serialization.JsonIgnore]
    public string AccountName =>
        !string.IsNullOrWhiteSpace(Email) ? Email.Trim() : DisplayName;

    public DateTime CreatedUtc { get; set; }
}
