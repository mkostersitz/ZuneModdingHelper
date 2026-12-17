using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ZuneModCore.PrivateServer;

/// <summary>
/// What the Private Server mod last applied, shared with the Private Server Accounts mod
/// so it can offer the same server. Stored in %AppData%\ZuneModCore\PrivateServer.json.
/// </summary>
public class PrivateServerSettings
{
    private static readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZuneModCore", "PrivateServer.json");

    private static readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    /// <summary>The server's IP address, as written to the hosts file.</summary>
    public string? ServerIp { get; set; }

    /// <summary>Thumbprints of the CA certificates this tool added to the machine's trusted roots.</summary>
    public string[] AddedCaThumbprints { get; set; } = [];

    /// <summary>The CA certificate files last used, so the options can be pre-filled.</summary>
    public string? CaCertificatePaths { get; set; }

    /// <summary>Base URL of the login service's admin endpoint, e.g. http://192.168.88.46:8074.</summary>
    public string? AdminUrl { get; set; }

    /// <summary>The admin key, encrypted for the current Windows user (DPAPI), if the user asked to remember it.</summary>
    public string? ProtectedAdminKey { get; set; }

    public static async Task<PrivateServerSettings> LoadAsync()
    {
        try
        {
            if (File.Exists(_path))
            {
                await using var stream = File.OpenRead(_path);
                return await JsonSerializer.DeserializeAsync<PrivateServerSettings>(stream, _json) ?? new();
            }
        }
        catch (JsonException) { }
        return new();
    }

    public async Task SaveAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await using var stream = File.Create(_path);
        await JsonSerializer.SerializeAsync(stream, this, _json);
    }

    public string? GetAdminKey()
    {
        if (string.IsNullOrEmpty(ProtectedAdminKey))
            return null;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedAdminKey), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public void SetAdminKey(string? key)
    {
        ProtectedAdminKey = string.IsNullOrEmpty(key)
            ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    // The login service has no host port; it is reached through nginx/Traefik under its original
    // name, which the Private Server mod maps to the server (HTTPS trusted via zune-root-ca.crt).
    public string DefaultAdminUrl => "https://login.zune.net";
}
