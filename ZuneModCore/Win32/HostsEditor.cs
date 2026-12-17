using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ZuneModCore.Win32;

public static partial class HostsEditor
{
    private static readonly char[] _whitespace = [' ', '\t'];

    internal static string _hostsPath = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\drivers\etc\hosts");

    [GeneratedRegex(@"(?<ip>\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})\s+(?<name>[\w.-]+?)(\s+|$)")]
    private static partial Regex HostsEntryRegex();

    public static async Task AddOrUpdateHostnamesWithIPAsync(IEnumerable<HostsEntry> newEntries)
    {
        var unhandledEntries = newEntries
            .ToDictionary(e => e.Hostname, e => e.IPAddress);

        var hostLines = await ReadHostsFileAsync();

        // Update existing entries
        Regex rx = HostsEntryRegex();
        for (int l = 0; l < hostLines.Count; l++)
        {
            var line = hostLines[l].Trim();

            // Ignore comments and empty lines
            if (line.Length <= 0 || line[0] is '#')
                continue;

            var match = rx.Match(line);
            if (!match.Success)
                continue;

            var hostname = match.Groups["name"].Value;
            var ip = match.Groups["ip"].Value;

            // Ignore entries we've already handled
            if (!unhandledEntries.TryGetValue(hostname, out var newIP))
                continue;

            // Avoid changing lines when we don't have to. This
            // preserves trivia such as whitespace and comments when possible
            if (IPAddress.Parse(ip) == newIP)
                continue;

            // Reconstruct entry with new IP address
            hostLines[l] = $"{newIP} {hostname}";

            // Track that we handled this domain
            unhandledEntries.Remove(hostname);
        }

        // Add any entries that didn't already exist
        if (unhandledEntries.Count > 0)
        {
            foreach (var (hostname, ip) in unhandledEntries)
                hostLines.Add($"{ip} {hostname}");
        }

        await WriteHostsFileAsync(hostLines);
    }

    /// <summary>
    /// Removes every hosts line tagged with <paramref name="marker"/>, removes the given hostnames
    /// from any other line (dropping lines left with no hostname), then appends
    /// <paramref name="newEntries"/> tagged with <paramref name="marker"/>.
    /// A copy of the original file is kept next to it as <c>hosts.zmh.bak</c>.
    /// </summary>
    /// <returns>The hostnames that were removed from untagged lines.</returns>
    public static async Task<IReadOnlyList<string>> ReplaceTaggedEntriesAsync(string marker,
        IEnumerable<string> hostnamesToRemove, IEnumerable<HostsEntry> newEntries)
    {
        var drop = new HashSet<string>(hostnamesToRemove, StringComparer.OrdinalIgnoreCase);
        List<string> removed = [];
        var tag = "# " + marker;

        var lines = await ReadHostsFileAsync();
        List<string> result = new(lines.Count);
        foreach (var line in lines)
        {
            if (line.Contains(tag, StringComparison.Ordinal))
                continue;

            var hashIdx = line.IndexOf('#');
            var body = hashIdx >= 0 ? line[..hashIdx] : line;
            var comment = hashIdx >= 0 ? line[hashIdx..] : string.Empty;
            var fields = body.Split(_whitespace, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || !fields.Skip(1).Any(drop.Contains))
            {
                result.Add(line);
                continue;
            }

            removed.AddRange(fields.Skip(1).Where(drop.Contains));
            var keptNames = fields.Skip(1).Where(f => !drop.Contains(f)).ToArray();
            if (keptNames.Length > 0)
                result.Add($"{fields[0]} {string.Join(' ', keptNames)}{(comment.Length > 0 ? " " + comment : string.Empty)}");
        }

        result.AddRange(newEntries.Select(e => $"{e.IPAddress} {e.Hostname} {tag}"));

        File.Copy(_hostsPath, _hostsPath + ".zmh.bak", overwrite: true);
        await WriteHostsFileAsync(result);
        return removed;
    }

    /// <summary>
    /// Removes the given hostnames from the hosts file, but only where they point at
    /// one of <paramref name="onlyIfIp"/> (or at any address, if it is <see langword="null"/>).
    /// </summary>
    public static async Task<int> RemoveHostnamesAsync(IEnumerable<string> hostnames, IEnumerable<IPAddress>? onlyIfIp = null)
    {
        var drop = new HashSet<string>(hostnames, StringComparer.OrdinalIgnoreCase);
        var ips = onlyIfIp?.ToHashSet();
        int removed = 0;

        var lines = await ReadHostsFileAsync();
        List<string> result = new(lines.Count);
        foreach (var line in lines)
        {
            var hashIdx = line.IndexOf('#');
            var body = hashIdx >= 0 ? line[..hashIdx] : line;
            var comment = hashIdx >= 0 ? line[hashIdx..] : string.Empty;
            var fields = body.Split(_whitespace, StringSplitOptions.RemoveEmptyEntries);
            bool ipMatches = fields.Length >= 2 && (ips is null || (IPAddress.TryParse(fields[0], out var ip) && ips.Contains(ip)));
            if (!ipMatches || !fields.Skip(1).Any(drop.Contains))
            {
                result.Add(line);
                continue;
            }

            var keptNames = fields.Skip(1).Where(f => !drop.Contains(f)).ToArray();
            removed += fields.Length - 1 - keptNames.Length;
            if (keptNames.Length > 0)
                result.Add($"{fields[0]} {string.Join(' ', keptNames)}{(comment.Length > 0 ? " " + comment : string.Empty)}");
        }

        if (removed > 0)
            await WriteHostsFileAsync(result);
        return removed;
    }

    private static async Task<List<string>> ReadHostsFileAsync()
    {
        var lines = await File.ReadAllLinesAsync(_hostsPath);
        return lines.ToList();
    }

    private static async Task WriteHostsFileAsync(List<string> lines)
    {
        await File.WriteAllLinesAsync(_hostsPath, lines);
    }
}

public class HostsEntry(IPAddress ipAddress, string hostname, string? originalString = null)
    : IEquatable<HostsEntry>
{
    private IPAddress _ipAddress = ipAddress;
    private string _hostname = hostname;
    private string? _originalString = originalString;

    public IPAddress IPAddress
    {
        get => _ipAddress;
        set
        {
            _originalString = null;
            _ipAddress = value;
        }
    }

    public string Hostname
    {
        get => _hostname;
        set
        {
            _originalString = null;
            _hostname = value;
        }
    }

    public bool Equals(HostsEntry? other)
    {
        if (other is null)
            return false;

        return IPAddress.Equals(other.IPAddress)
            && Hostname.Equals(other.Hostname, StringComparison.InvariantCulture);
    }

    public override bool Equals(object obj) => Equals(obj as HostsEntry);

    public override string ToString() => _originalString ?? $"{IPAddress} {Hostname}";

    public override int GetHashCode() => (IPAddress, Hostname).GetHashCode();
}
