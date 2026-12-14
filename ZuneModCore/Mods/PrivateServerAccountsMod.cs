using Microsoft.Extensions.Logging;
using OwlCore.AbstractUI.Models;
using OwlCore.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZuneModCore.PrivateServer;

namespace ZuneModCore.Mods;

public class PrivateServerAccountsModFactory : DIModFactoryBase<PrivateServerAccountsMod>
{
    public override ModMetadata Metadata { get; } = new()
    {
        Id = nameof(PrivateServerAccountsMod),
        Title = "Private Server Accounts",
        Author = "mkostersitz",
        Version = new(1, 0),
        Description = "Adds a user to your private Zune server, or changes a user's password. " +
            "Each apply creates one account (and its Zune member), which can then sign in to the Zune software.",
        ExtendedDescription = "Needs ZuneNetApi's account endpoint, which is on when ZUNE_ADMIN_KEY is set in the server's .env " +
            "(then run docker compose up -d login). Enter that key here. The endpoint is on the login service at https://login.zune.net (apply the Private Server mod first). " +
            "Resetting this mod does nothing: accounts stay on the server.",
    };
}

public class PrivateServerAccountsMod(ModMetadata metadata, ILogger<PrivateServerAccountsMod> log) : Mod(metadata), IAsyncInit
{
    private AbstractTextBox _urlBox = null!;
    private AbstractTextBox _keyBox = null!;
    private AbstractBoolean _rememberKey = null!;
    private AbstractButton _listButton = null!;
    private AbstractTextBox _userBox = null!;
    private AbstractTextBox _tagBox = null!;
    private AbstractTextBox _passwordBox = null!;
    private AbstractTextBox _confirmBox = null!;
    private AbstractBoolean _changePassword = null!;

    public override IReadOnlyList<Type>? DependentMods => null;

    public bool IsInitialized { get; private set; }

    public override AbstractUICollection? GetDefaultOptionsUI()
    {
        _urlBox = new AbstractTextBox("adminUrl", string.Empty, "https://login.zune.net")
        {
            Title = "server",
            TooltipText = "Address of ZuneNetApi's login service: https://login.zune.net once the Private Server mod is applied.",
        };
        _keyBox = new AbstractTextBox("adminKey_secret", string.Empty, "ZUNE_ADMIN_KEY")
        {
            Subtitle = "ADMIN KEY (ZUNE_ADMIN_KEY IN THE SERVER'S .ENV)",
        };
        _rememberKey = new AbstractBoolean("rememberKey", "Remember the admin key on this PC (encrypted for your Windows account)") { State = true };
        _listButton = new AbstractButton("listAccounts", "check connection and list accounts", "", AbstractButtonType.Generic);

        _userBox = new AbstractTextBox("userName", string.Empty, "you@example.com")
        {
            Title = "account",
            Subtitle = "SIGN-IN NAME (WHAT YOU TYPE IN THE ZUNE SIGN-IN BOX)",
        };
        _tagBox = new AbstractTextBox("zuneTag", string.Empty, "Zune tag")
        {
            Subtitle = "ZUNE TAG (UP TO 15 LETTERS, DIGITS OR SPACES)",
        };
        _passwordBox = new AbstractTextBox("password_secret", string.Empty) { Subtitle = "PASSWORD" };
        _confirmBox = new AbstractTextBox("confirmPassword_secret", string.Empty) { Subtitle = "CONFIRM PASSWORD" };
        _changePassword = new AbstractBoolean("changePassword", "This account exists: change its password instead (Zune tag is ignored)");

        return new AbstractUICollection(nameof(PrivateServerAccountsMod))
        {
            _urlBox, _keyBox, _rememberKey, _listButton,
            _userBox, _tagBox, _passwordBox, _confirmBox, _changePassword,
        };
    }

    public async Task InitAsync(CancellationToken token = default)
    {
        if (IsInitialized)
            return;

        _ = OptionsUI;
        var settings = await PrivateServerSettings.LoadAsync();
        _urlBox.Value = !string.IsNullOrEmpty(settings.AdminUrl) ? settings.AdminUrl : settings.DefaultAdminUrl;
        _keyBox.Value = settings.GetAdminKey() ?? string.Empty;
        _listButton.Clicked += OnListClicked;

        IsInitialized = true;
    }

    public override async Task<string?> Apply()
    {
        string url = _urlBox.Value?.Trim() ?? string.Empty;
        string key = CleanKey(_keyBox.Value);
        string userName = _userBox.Value?.Trim() ?? string.Empty;
        string zuneTag = _tagBox.Value?.Trim() ?? string.Empty;
        string password = _passwordBox.Value ?? string.Empty;

        if (url.Length == 0)
            return "Enter the server address, such as https://login.zune.net.";
        if (key.Length == 0)
            return "Enter the admin key (ZUNE_ADMIN_KEY from the server's .env).";
        if (userName.Length == 0)
            return "Enter a sign-in name.";
        if (!_changePassword.State && zuneTag.Length == 0)
            return "Enter a Zune tag.";
        if (password.Length == 0)
            return "Enter a password.";
        if (password != (_confirmBox.Value ?? string.Empty))
            return "The passwords don't match.";

        string? error;
        try
        {
            using var client = new PrivateServerAdminClient(url, key);
            error = _changePassword.State
                ? await client.SetPasswordAsync(userName, password)
                : await client.CreateAsync(userName, zuneTag, password);
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }

        if (error is not null)
            return error;

        log.LogInformation(_changePassword.State ? "Changed the password of {UserName}" : "Created account {UserName}", userName);
        await SaveSettingsAsync(url, key);

        // Don't keep the password around for the next apply.
        _passwordBox.Value = _confirmBox.Value = string.Empty;
        return null;
    }

    /// <summary>
    /// Accepts the key as copied from .env: drops surrounding whitespace and quotes and a
    /// leading "ZUNE_ADMIN_KEY=", which are easy to paste by accident.
    /// </summary>
    internal static string CleanKey(string? value)
    {
        var key = (value ?? string.Empty).Trim();
        const string prefix = "ZUNE_ADMIN_KEY=";
        if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            key = key[prefix.Length..].Trim();
        return key.Trim('"', '\'').Trim();
    }

    public override Task<string?> Reset() => Task.FromResult<string?>(null);

    private async Task SaveSettingsAsync(string url, string key)
    {
        var settings = await PrivateServerSettings.LoadAsync();
        settings.AdminUrl = url;
        settings.SetAdminKey(_rememberKey.State ? key : null);
        await settings.SaveAsync();
    }

    private async void OnListClicked(object? sender, EventArgs e)
    {
        string url = _urlBox.Value?.Trim() ?? string.Empty;
        string key = CleanKey(_keyBox.Value);
        if (url.Length == 0 || key.Length == 0)
        {
            _listButton.Subtitle = "Enter the server address and admin key first.";
            return;
        }

        _listButton.Subtitle = "Connecting...";
        try
        {
            using var client = new PrivateServerAdminClient(url, key);
            var (error, accounts) = await client.ListAsync();
            if (error is not null)
            {
                _listButton.Subtitle = error;
                return;
            }

            _listButton.Subtitle = accounts.Count == 0
                ? "Connected. There are no accounts yet."
                : $"Connected. {accounts.Count} account(s): " +
                  string.Join(", ", accounts.Select(a => a.ZuneTag is null ? a.UserName : $"{a.UserName} ({a.ZuneTag})"));
            await SaveSettingsAsync(url, key);
        }
        catch (ArgumentException ex)
        {
            _listButton.Subtitle = ex.Message;
        }
    }
}
