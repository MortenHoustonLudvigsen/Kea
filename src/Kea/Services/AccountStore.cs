using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kea.Models;

namespace Kea.Services;

public sealed class AccountStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly string[] Palette =
    [
        "#4C8BF5",
        "#E06C75",
        "#98C379",
        "#E5C07B",
        "#C678DD",
        "#56B6C2",
        "#D19A66",
        "#61AFEF"
    ];

    private readonly string _filePath;
    private readonly List<Account> _accounts = [];
    private Guid? _selectedAccountId;
    private WorkspaceKind _selectedWorkspace = WorkspaceKind.Mail;

    public AccountStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.DataFolderName,
            "accounts.json");
    }

    public event EventHandler? Changed;

    public string FilePath => _filePath;

    public IReadOnlyList<Account> Accounts => _accounts;

    public Guid? SelectedAccountId => _selectedAccountId;

    public WorkspaceKind SelectedWorkspace => _selectedWorkspace;

    public Account? SelectedAccount =>
        _selectedAccountId is Guid id
            ? _accounts.FirstOrDefault(account => account.Id == id)
            : null;

    public void Load()
    {
        _accounts.Clear();
        _selectedAccountId = null;
        _selectedWorkspace = WorkspaceKind.Mail;

        if (File.Exists(_filePath))
        {
            try
            {
                var json = File.ReadAllText(_filePath);
                var document = JsonSerializer.Deserialize<AccountStoreDocument>(json, JsonOptions);
                if (document?.Accounts is { Count: > 0 })
                {
                    foreach (var account in document.Accounts)
                    {
                        if (account.Id == Guid.Empty)
                        {
                            account.Id = Guid.NewGuid();
                        }

                        if (string.IsNullOrWhiteSpace(account.DisplayName))
                        {
                            account.DisplayName = "Account";
                        }

                        if (account.IsWebsite)
                        {
                            if (WebsiteUrl.TryNormalize(account.Url, out var url))
                            {
                                account.Url = url;
                                account.DisplayName = WebsiteUrl.NameFor(url);
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(account.Email))
                        {
                            account.Email = account.Email.Trim();
                            account.DisplayName = account.Email;
                        }

                        if (string.IsNullOrWhiteSpace(account.Color))
                        {
                            account.Color = NextColor();
                        }

                        _accounts.Add(account);
                    }

                    _selectedAccountId = document.SelectedAccountId;
                    _selectedWorkspace = WorkspaceKind.Mail;
                }
            }
            catch (JsonException)
            {
                _accounts.Clear();
                _selectedAccountId = null;
                _selectedWorkspace = WorkspaceKind.Mail;
            }
        }

        EnsureDefaultAccount();
        EnsureValidSelection();
        Save();
    }

    public Account EnsureDefaultAccount()
    {
        if (_accounts.Count > 0)
        {
            return SelectedAccount ?? _accounts[0];
        }

        var account = CreateAccount("Account 1");
        _accounts.Add(account);
        _selectedAccountId = account.Id;
        Save();
        RaiseChanged();
        return account;
    }

    public Account Add(string? displayName = null, string? color = null)
    {
        var name = string.IsNullOrWhiteSpace(displayName)
            ? $"Account {_accounts.Count + 1}"
            : displayName.Trim();

        var account = CreateAccount(name, color);
        _accounts.Add(account);
        _selectedAccountId = account.Id;
        Save();
        RaiseChanged();
        return account;
    }

    public Account? FindWebsite(string url) =>
        _accounts.FirstOrDefault(account =>
            account.IsWebsite && string.Equals(account.Url, url, StringComparison.Ordinal));

    public Account AddWebsite(string url)
    {
        if (!WebsiteUrl.TryNormalize(url, out var normalized))
        {
            throw new ArgumentException("Enter a valid HTTP or HTTPS website address.", nameof(url));
        }

        if (FindWebsite(normalized) is not null)
        {
            throw new InvalidOperationException("This website has already been added.");
        }

        var account = CreateAccount(WebsiteUrl.NameFor(normalized), WebsiteAvatar.ColorFor(normalized));
        account.Kind = AccountKind.Website;
        account.Url = normalized;
        _accounts.Add(account);
        _selectedAccountId = account.Id;
        Save();
        RaiseChanged();
        return account;
    }

    public bool Move(Guid id, int offset)
    {
        var index = _accounts.FindIndex(account => account.Id == id);
        if (index < 0 || offset == 0)
        {
            return false;
        }

        var target = index + offset;
        if (target < 0 || target >= _accounts.Count)
        {
            return false;
        }

        var account = _accounts[index];
        _accounts.RemoveAt(index);
        _accounts.Insert(target, account);
        try
        {
            Save();
        }
        catch
        {
            _accounts.RemoveAt(target);
            _accounts.Insert(index, account);
            throw;
        }

        RaiseChanged();
        return true;
    }

    public bool Remove(Guid id)
    {
        var index = _accounts.FindIndex(account => account.Id == id);
        if (index < 0)
        {
            return false;
        }

        _accounts.RemoveAt(index);

        if (_accounts.Count == 0)
        {
            var fallback = CreateAccount("Account 1");
            _accounts.Add(fallback);
            _selectedAccountId = fallback.Id;
        }
        else if (_selectedAccountId == id)
        {
            var nextIndex = Math.Min(index, _accounts.Count - 1);
            _selectedAccountId = _accounts[nextIndex].Id;
        }

        Save();
        RaiseChanged();
        return true;
    }

    public void Select(Guid id)
    {
        if (_accounts.All(account => account.Id != id))
        {
            throw new InvalidOperationException($"Account {id} was not found.");
        }

        if (_selectedAccountId == id)
        {
            return;
        }

        _selectedAccountId = id;
        Save();
        RaiseChanged();
    }

    public bool SetEmail(Guid id, string email)
    {
        var account = _accounts.FirstOrDefault(item => item.Id == id);
        if (account is null)
        {
            throw new InvalidOperationException($"Account {id} was not found.");
        }

        if (account.IsWebsite || string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var normalized = email.Trim();
        if (string.Equals(account.Email, normalized, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(account.DisplayName, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        account.Email = normalized;
        account.DisplayName = normalized;
        Save();
        RaiseChanged();
        return true;
    }

    public void SetColor(Guid id, string color)
    {
        var account = _accounts.FirstOrDefault(item => item.Id == id);
        if (account is null)
        {
            throw new InvalidOperationException($"Account {id} was not found.");
        }

        if (string.IsNullOrWhiteSpace(color))
        {
            throw new ArgumentException("Account color is required.", nameof(color));
        }

        if (string.Equals(account.Color, color, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        account.Color = color;
        Save();
        RaiseChanged();
    }

    public void SelectWorkspace(WorkspaceKind workspace)
    {
        if (_selectedWorkspace == workspace)
        {
            return;
        }

        _selectedWorkspace = workspace;
        Save();
        RaiseChanged();
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new AccountStoreDocument
        {
            SelectedAccountId = _selectedAccountId,
            SelectedWorkspace = _selectedWorkspace,
            Accounts = [.. _accounts]
        };

        var json = JsonSerializer.Serialize(document, JsonOptions);
        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Copy(tempPath, _filePath, overwrite: true);
        File.Delete(tempPath);
    }

    private void EnsureValidSelection()
    {
        if (_selectedAccountId is Guid selected && _accounts.Any(account => account.Id == selected))
        {
            return;
        }

        _selectedAccountId = _accounts.Count > 0 ? _accounts[0].Id : null;
    }

    private Account CreateAccount(string displayName, string? color = null)
    {
        return new Account
        {
            Id = Guid.NewGuid(),
            DisplayName = displayName,
            Color = string.IsNullOrWhiteSpace(color) ? NextColor() : color,
            CreatedUtc = DateTime.UtcNow
        };
    }

    private string NextColor() => Palette[_accounts.Count % Palette.Length];

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class AccountStoreDocument
    {
        public Guid? SelectedAccountId { get; set; }

        public WorkspaceKind SelectedWorkspace { get; set; } = WorkspaceKind.Mail;

        public List<Account> Accounts { get; set; } = [];
    }
}
