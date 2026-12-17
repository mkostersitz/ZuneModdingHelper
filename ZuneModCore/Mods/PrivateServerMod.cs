using Microsoft.Extensions.Logging;
using OwlCore.AbstractUI.Models;
using OwlCore.ComponentModel;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ZuneModCore.PrivateServer;
using ZuneModCore.Win32;
using static ZuneModCore.Mods.FeaturesOverrideMod;

namespace ZuneModCore.Mods;

public class PrivateServerModFactory : DIModFactoryBase<PrivateServerMod>
{
    public override ModMetadata Metadata { get; } = new()
    {
        Id = nameof(PrivateServerMod),
        Title = "Private Server",
        Author = "mkostersitz",
        Version = new(1, 0),
        Description = "Points the Zune software at your own ZuneNetApi server, sign-in included. " +
            "The original zune.net names are mapped to your server in the hosts file, so the Zune software itself is not patched.",
        ExtendedDescription = "Also maps login.live.com and live.zune.net to the server, so you can sign in with an account " +
            "created on it (see the Private Server Accounts mod), and trusts the server's private CA certificates " +
            "(zune-root-ca.crt for *.zune.net and zune-signin-ca.crt for login.live.com). " +
            "Only the Zune software's sign-in is answered by your server: every other login.live.com request is passed through to Microsoft. " +
            "Reset the Community Webservices mod first if it is applied.",
    };
}

public class PrivateServerMod(ModMetadata metadata, ILogger<PrivateServerMod> log) : Mod(metadata), IAsyncInit
{
    internal const string HOSTS_MARKER = "zmh-private-server";

    private const string ICON_TESTING = "\uE72C";
    private const string ICON_SUCCESS = "\uE73E";
    private const string ICON_UNREACHABLE = "\uF384";
    private const string ICON_UNAVAILABLE = "\uE894";

    /// <summary>Hosts that ZuneNetApi answers under their original names (see its docker-compose.yml).</summary>
    internal static readonly (string Description, string Hostname)[] ZuneHosts =
    [
        ("Catalog", "catalog.zune.net"),
        ("Catalog (SSL)", "catalog-ssl.zune.net"),
        ("Image catalog", "image.catalog.zune.net"),
        ("Commerce", "commerce.zune.net"),
        ("Commerce (SSL)", "commerce-ssl.zune.net"),
        ("Inbox", "inbox.zune.net"),
        ("Inbox (SSL)", "inbox-ssl.zune.net"),
        ("Login", "login.zune.net"),
        ("Login (SSL)", "login-ssl.zune.net"),
        ("Mix", "mix.zune.net"),
        ("Mix (SSL)", "mix-ssl.zune.net"),
        ("Social", "socialapi.zune.net"),
        ("Social (SSL)", "socialapi-ssl.zune.net"),
        ("Comments", "comments.zune.net"),
        ("Tiles", "tiles.zune.net"),
        ("Tiles (SSL)", "tiles-ssl.zune.net"),
        ("Tuners", "tuners.zune.net"),
        ("Tuners (SSL)", "tuners-ssl.zune.net"),
        ("Resources", "resources.zune.net"),
        ("Statistics", "stats.zune.net"),
    ];

    /// <summary>Album metadata and art, served by the server's metaservices / mix routes.</summary>
    internal static readonly string[] MetaservicesHosts =
    [
        "toc.music.metaservices.microsoft.com",
        "info.music.metaservices.microsoft.com",
        "images.metaservices.microsoft.com",
        "redir.metaservices.microsoft.com",
        "windowsmedia.com",
    ];

    /// <summary>Sign-in: msidcrl40.dll only talks to login.live.com; zunehost opens live.zune.net afterwards.</summary>
    internal static readonly string[] SignInHosts = ["login.live.com", "live.zune.net"];

    /// <summary>
    /// Usage telemetry (WebTrends dcs.gif pings, SQM uploads). The server answers these with an
    /// empty reply and keeps nothing, so the Zune software stops waiting on DNS failures.
    /// resources.zune.net/shipasserts.xml is covered by <see cref="ZuneHosts"/>.
    /// </summary>
    internal static readonly string[] TelemetryHosts = ["m.webtrends.com", "sqm.microsoft.com"];

    /// <summary>
    /// A hosts entry for this makes msidcrl download a ppcrlconfig that fails its signature check,
    /// so it is always removed (never added).
    /// </summary>
    private const string CLIENTCONFIG_HOST = "clientconfig.passport.net";

    private static readonly string[] _affectedFeatures =
    [
        "Marketplace", "MBRPreview", "Music", "MusicVideos", "Picks", "Podcasts",
        "Sign In Available", "Social", "SocialMarketplace",
    ];

    private AbstractTextBox _ipBox = null!;
    private AbstractTextBox _caBox = null!;
    private AbstractBoolean _signInBool = null!;
    private AbstractBoolean _metaBool = null!;
    private AbstractDataList _statusList = null!;

    private readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource _cts = new();

    public override IReadOnlyList<Type>? DependentMods => null;

    public bool IsInitialized { get; private set; }

    public override AbstractUICollection? GetDefaultOptionsUI()
    {
        _ipBox = new AbstractTextBox("serverIp", string.Empty, "192.168.1.10")
        {
            Title = "server",
            TooltipText = "IP address of the machine running ZuneNetApi (Traefik on ports 80 and 443).",
        };
        _caBox = new AbstractTextBox("caCertificates", string.Empty, @"C:\zune\zune-root-ca.crt; C:\zune\zune-signin-ca.crt")
        {
            Title = "certificates",
            Subtitle = "CA CERTIFICATE FILES TO TRUST, SEPARATED BY ;",
            TooltipText = "zune-root-ca.crt (make-certs.sh) for HTTPS to *.zune.net, and zune-signin-ca.crt " +
                "(scripts/make-login-live-cert.sh) for sign-in. Leave empty if they are already trusted.",
        };
        _signInBool = new AbstractBoolean("routeSignIn", "Sign in with accounts on this server (login.live.com, live.zune.net)") { State = true };
        _metaBool = new AbstractBoolean("routeMetaservices", "Get album info and art from this server (metaservices)") { State = true };
        _statusList = new AbstractDataList("serviceStatus",
            ZuneHosts.Select(h => new AbstractUIMetadata("svc_" + h.Hostname) { Title = h.Description, IconCode = ICON_TESTING }))
        {
            Subtitle = "AVAILABILITY OF EACH SERVICE ON THE SERVER",
            IsUserEditingEnabled = false,
            PreferredDisplayMode = AbstractDataListPreferredDisplayMode.Grid,
        };

        return new AbstractUICollection(nameof(PrivateServerMod))
        {
            _ipBox, _caBox, _signInBool, _metaBool, _statusList,
        };
    }

    public async Task InitAsync(CancellationToken token = default)
    {
        if (IsInitialized)
            return;

        _ = OptionsUI;
        var settings = await PrivateServerSettings.LoadAsync();
        _ipBox.ValueChanged += OnServerIpChanged;
        _ipBox.Value = settings.ServerIp ?? string.Empty;
        _caBox.Value = settings.CaCertificatePaths ?? string.Empty;

        IsInitialized = true;
    }

    public override async Task<string?> Apply()
    {
        if (!IPAddress.TryParse(_ipBox.Value?.Trim(), out var ip))
            return $"\"{_ipBox.Value}\" is not an IP address. Enter the address of your ZuneNetApi server, such as 192.168.1.10.";

        if (IsCommunityWebservicesPatchApplied())
            return "The Community Webservices mod has patched ZuneService.dll to use another server. Reset that mod first, then apply this one.";

        var settings = await PrivateServerSettings.LoadAsync();

        // Trust the CA certificates first: if a file is wrong, nothing else has changed yet.
        List<string> added;
        try
        {
            added = TrustCertificates(_caBox.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            return $"Couldn't trust the CA certificates: {ex.Message}";
        }

        List<string> hostnames = [.. ZuneHosts.Select(h => h.Hostname), .. TelemetryHosts];
        if (_metaBool.State)
            hostnames.AddRange(MetaservicesHosts);
        if (_signInBool.State)
            hostnames.AddRange(SignInHosts);

        try
        {
            // Replace any earlier entries for these names (including the Community Webservices
            // mod's and those from Set-ZunePrivateServer.ps1 / Set-ZuneLocalSignIn.ps1).
            var toRemove = hostnames.Concat(MetaservicesHosts).Concat(SignInHosts).Append(CLIENTCONFIG_HOST);
            var replaced = await HostsEditor.ReplaceTaggedEntriesAsync(HOSTS_MARKER, toRemove,
                hostnames.Select(h => new HostsEntry(ip, h)));
            if (replaced.Count > 0)
                log.LogInformation("Replaced existing hosts entries for {Hostnames}", string.Join(", ", replaced));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't update the hosts file: {ex.Message}. Run the Zune Modding Helper as administrator and make sure no other program (such as antivirus) is locking the file.";
        }
        FlushDns();

        settings.ServerIp = ip.ToString();
        settings.CaCertificatePaths = _caBox.Value;
        settings.AddedCaThumbprints = settings.AddedCaThumbprints.Union(added, StringComparer.OrdinalIgnoreCase).ToArray();
        if (string.IsNullOrEmpty(settings.AdminUrl))
            settings.AdminUrl = settings.DefaultAdminUrl;
        await settings.SaveAsync();

        bool overridesOk = true;
        foreach (var feature in _affectedFeatures)
            overridesOk &= SetFeatureOverride(feature, true);
        if (!overridesOk)
            return "The server is set up, but some feature overrides couldn't be set, so parts of the Zune software may stay hidden. Try the Features Override mod.";

        return null;
    }

    public override async Task<string?> Reset()
    {
        var settings = await PrivateServerSettings.LoadAsync();
        try
        {
            await HostsEditor.ReplaceTaggedEntriesAsync(HOSTS_MARKER, [], []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't update the hosts file: {ex.Message}";
        }
        FlushDns();

        List<string> notRemoved = [];
        using (var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine))
        {
            store.Open(OpenFlags.ReadWrite);
            foreach (var thumbprint in settings.AddedCaThumbprints)
            {
                var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false);
                try
                {
                    foreach (var cert in found)
                        store.Remove(cert);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    notRemoved.Add(thumbprint);
                }
            }
        }

        settings.AddedCaThumbprints = [.. notRemoved];
        await settings.SaveAsync();

        foreach (var feature in _affectedFeatures)
            SetFeatureOverride(feature, false);

        return notRemoved.Count == 0 ? null
            : $"The hosts entries were removed, but these CA certificates couldn't be: {string.Join(", ", notRemoved)}. Remove them in certlm.msc (Trusted Root Certification Authorities).";
    }

    private List<string> TrustCertificates(string? paths)
    {
        List<string> added = [];
        if (string.IsNullOrWhiteSpace(paths))
            return added;

        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        foreach (var raw in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var path = raw.Trim('"');
            if (!File.Exists(path))
                throw new FileNotFoundException($"'{path}' doesn't exist.", path);

            using var cert = new X509Certificate2(path);
            if (!IsCertificateAuthority(cert))
                throw new ArgumentException($"'{path}' ({cert.Subject}) is not a CA certificate. Pick the CA (…-ca.crt), not the server's own certificate.");

            if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, false).Count > 0)
            {
                log.LogInformation("CA {Subject} is already trusted", cert.Subject);
                continue;
            }

            store.Add(cert);
            added.Add(cert.Thumbprint);
            log.LogInformation("Trusted CA {Subject} ({Thumbprint})", cert.Subject, cert.Thumbprint);
        }
        return added;
    }

    private static bool IsCertificateAuthority(X509Certificate2 cert) =>
        cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority);

    private bool IsCommunityWebservicesPatchApplied()
    {
        // WebservicesMod records "BinaryPatch" when it rewrote ZuneService.dll's endpoints.
        var methodFile = Path.Combine(Path.GetDirectoryName(StorageDirectory)!, nameof(WebservicesMod), "AppliedMethod.txt");
        try
        {
            return File.Exists(methodFile) && File.ReadAllText(methodFile).Trim() == "BinaryPatch";
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void FlushDns()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "ipconfig /flushdns failed");
        }
    }

    private async void OnServerIpChanged(object? sender, string value)
    {
        await _cts.CancelAsync();
        _cts = new();
        var token = _cts.Token;

        var items = _statusList.Items.OfType<AbstractUIMetadata>().ToList();
        if (!IPAddress.TryParse(value?.Trim(), out var ip))
        {
            foreach (var item in items)
            {
                item.IconCode = ICON_UNREACHABLE;
                item.Subtitle = "Enter an IP address";
            }
            return;
        }

        foreach (var item in items)
        {
            item.IconCode = ICON_TESTING;
            item.Subtitle = "Testing...";
        }

        await Task.WhenAll(items.Select(item => UpdateStatusAsync(item, ip, token)));
    }

    /// <summary>
    /// Asks the server for the service by its original name (Host header), which is how the
    /// Zune software will reach it once the hosts file points there.
    /// </summary>
    private async Task UpdateStatusAsync(AbstractUIMetadata item, IPAddress ip, CancellationToken token)
    {
        var hostname = item.Id["svc_".Length..];
        var host = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{host}/");
        request.Headers.Host = hostname;

        try
        {
            using var response = await _client.SendAsync(request, token);
            if (token.IsCancellationRequested)
                return;

            // Traefik answers 404 for a name no router claims; a service's own root may 404 too,
            // so only Traefik's plain "404 page not found" counts as missing.
            var body = response.StatusCode == HttpStatusCode.NotFound ? await response.Content.ReadAsStringAsync(token) : string.Empty;
            bool missing = response.StatusCode == HttpStatusCode.NotFound && body.Trim() == "404 page not found";
            bool serverError = (int)response.StatusCode >= 500;
            item.IconCode = missing || serverError ? ICON_UNAVAILABLE : ICON_SUCCESS;
            item.Subtitle = missing ? "Not on this server" : serverError ? $"Error {(int)response.StatusCode}" : "OK";
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            item.IconCode = ICON_UNREACHABLE;
            item.Subtitle = ex is TaskCanceledException ? "Timed out" : "Unreachable";
        }
    }
}
