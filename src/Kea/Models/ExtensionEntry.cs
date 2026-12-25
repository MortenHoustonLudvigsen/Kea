namespace Kea.Models;

public sealed class ExtensionEntry
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "Extension";

    public string FolderPath { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string? BrowserExtensionId { get; set; }

    public bool OwnedByKea { get; set; }
}
