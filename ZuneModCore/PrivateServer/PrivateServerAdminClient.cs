using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZuneModCore.PrivateServer;

/// <summary>
/// Talks to the <c>/admin/accounts</c> endpoint of ZuneNetApi's login service, which is
/// on when the server's <c>ZUNE_ADMIN_KEY</c> is set.
/// </summary>
public sealed class PrivateServerAdminClient(string baseUrl, string adminKey) : IDisposable
{
    public const string KeyHeader = "X-Zune-Admin-Key";

    public record AccountInfo(string UserName, string? ZuneTag);

    private record ErrorBody(string? Error);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http = CreateClient(baseUrl, adminKey);

    private static HttpClient CreateClient(string baseUrl, string adminKey)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException($"\"{baseUrl}\" is not an http:// or https:// address.", nameof(baseUrl));

        var http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add(KeyHeader, adminKey);
        return http;
    }

    /// <summary>Lists the accounts. Returns an error message, or <see langword="null"/> and the list.</summary>
    public async Task<(string? Error, IReadOnlyList<AccountInfo> Accounts)> ListAsync(CancellationToken token = default)
    {
        try
        {
            using var response = await _http.GetAsync("admin/accounts", token);
            if (!response.IsSuccessStatusCode)
                return (await DescribeAsync(response), []);
            var accounts = await response.Content.ReadFromJsonAsync<List<AccountInfo>>(_json, token);
            return (null, accounts ?? []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (Describe(ex), []);
        }
    }

    /// <summary>Creates an account. Returns an error message, or <see langword="null"/> on success.</summary>
    public async Task<string?> CreateAsync(string userName, string zuneTag, string password, CancellationToken token = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("admin/accounts",
                new { userName, zuneTag, password }, _json, token);
            return response.IsSuccessStatusCode ? null : await DescribeAsync(response);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Describe(ex);
        }
    }

    /// <summary>Changes an account's password. Returns an error message, or <see langword="null"/> on success.</summary>
    public async Task<string?> SetPasswordAsync(string userName, string password, CancellationToken token = default)
    {
        try
        {
            using var response = await _http.PutAsJsonAsync($"admin/accounts/{Uri.EscapeDataString(userName.Trim())}/password",
                new { password }, _json, token);
            return response.IsSuccessStatusCode ? null : await DescribeAsync(response);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Describe(ex);
        }
    }

    private static async Task<string> DescribeAsync(HttpResponseMessage response)
    {
        string? serverMessage = null;
        try
        {
            serverMessage = (await response.Content.ReadFromJsonAsync<ErrorBody>(_json))?.Error;
        }
        catch { }

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound when serverMessage is null =>
                "The server's account endpoint is off. Set ZUNE_ADMIN_KEY in the server's .env and recreate the login container (docker compose up -d login).",
            HttpStatusCode.Unauthorized => "The server rejected the admin key.",
            _ => serverMessage ?? $"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.",
        };
    }

    private static string Describe(Exception ex) => ex switch
    {
        TaskCanceledException => "The server didn't answer in time.",
        HttpRequestException { InnerException: { } inner } => $"Couldn't reach the server: {inner.Message}",
        _ => $"Couldn't reach the server: {ex.Message}",
    };

    public void Dispose() => _http.Dispose();
}
