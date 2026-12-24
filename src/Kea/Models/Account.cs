namespace Kea.Models;

public sealed class Account
{
    public Guid Id { get; set; }

    public string DisplayName { get; set; } = "Account";

    public string Color { get; set; } = "#4C8BF5";

    public DateTime CreatedUtc { get; set; }
}
