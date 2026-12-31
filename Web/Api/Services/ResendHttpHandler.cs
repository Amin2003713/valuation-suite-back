using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Web.Api.Services;

/// <summary>
///     HTTP handler for the Resend API that resolves hostnames through
///     Cloudflare / Google DNS-over-HTTPS instead of the local resolver.
///     On Iranian servers api.resend.com is often not resolvable (or poisoned)
///     through the system DNS; asking 1.1.1.1 / dns.google over HTTPS keeps the
///     same request working. When DoH fails, the system resolver is the fallback.
/// </summary>
public static class ResendHttpHandler
{
    private const string CloudflareDoh = "https://cloudflare-dns.com/dns-query?name={0}&type=A";
    private const string GoogleDoh = "https://dns.google/resolve?name={0}&type=A";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private static readonly ConcurrentDictionary<string, (DateTime At, IPAddress[] Ips)> Cache = new();

    /// <summary>HTTP client used only for the DoH JSON queries (bootstrapped by IP — no DNS).</summary>
    private static readonly Lazy<HttpClient> DohClient = new(() =>
        new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectDohServer })
        {
            Timeout = TimeSpan.FromSeconds(8),
        });

    /// <summary>Primary handler for the named "Resend" HttpClient.</summary>
    public static SocketsHttpHandler Create()
        => new()
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression =
                DecompressionMethods.GZip |
                DecompressionMethods.Deflate
        };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;
        var ips = await ResolveAsync(host, ct);

        Exception? last = null;
        foreach (var ip in ips)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    private static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal))
            return [literal];

        if (Cache.TryGetValue(host, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
            return hit.Ips;

        var ips = await ResolveDohAsync(host, ct);
        if (ips.Length == 0)
            ips = await SystemDnsAsync(host, ct);

        if (ips.Length > 0)
            Cache[host] = (DateTime.UtcNow, ips);
        return ips;
    }

    private static async Task<IPAddress[]> ResolveDohAsync(string host, CancellationToken ct)
    {
        foreach (var template in new[] { CloudflareDoh, GoogleDoh })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, string.Format(template, Uri.EscapeDataString(host)));
                if (template == CloudflareDoh)
                    req.Headers.TryAddWithoutValidation("accept", "application/dns-json");

                using var res = await DohClient.Value.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) continue;

                await using var stream = await res.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var ips = ExtractAddresses(doc.RootElement);
                if (ips.Length > 0) return ips;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                /* Try the next DoH endpoint. */
            }
        }
        return [];
    }

    private static IPAddress[] ExtractAddresses(JsonElement root)
    {
        if (!root.TryGetProperty("Answer", out var answer) || answer.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<IPAddress>();
        foreach (var record in answer.EnumerateArray())
        {
            // 1 = A (IPv4), 28 = AAAA (IPv6). Prefer A; only use AAAA when no A exists.
            if (!record.TryGetProperty("type", out var type) || !record.TryGetProperty("data", out var data))
                continue;
            var t = type.ValueKind == JsonValueKind.Number ? type.GetInt32() : 0;
            if (t != 1) continue;
            if (IPAddress.TryParse(data.GetString(), out var ip)) list.Add(ip);
        }

        if (list.Count == 0)
        {
            foreach (var record in answer.EnumerateArray())
            {
                if (!record.TryGetProperty("type", out var type) || !record.TryGetProperty("data", out var data))
                    continue;
                var t = type.ValueKind == JsonValueKind.Number ? type.GetInt32() : 0;
                if (t != 28) continue;
                if (IPAddress.TryParse(data.GetString(), out var ip)) list.Add(ip);
            }
        }

        return [.. list];
    }

    private static async Task<IPAddress[]> SystemDnsAsync(string host, CancellationToken ct)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>
    ///     The DoH hosts themselves need no DNS: the known resolver IPs are used as
    ///     the TCP target while TLS still validates the hostname (SNI).
    /// </summary>
    private static async ValueTask<Stream> ConnectDohServer(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        string[] candidates = host.Contains("google", StringComparison.OrdinalIgnoreCase)
            ? ["8.8.8.8", "8.8.4.4"]
            : ["1.1.1.1", "1.0.0.1"];

        Exception? last = null;
        foreach (var candidate in candidates)
        {
            var ip = IPAddress.Parse(candidate);
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }
}
