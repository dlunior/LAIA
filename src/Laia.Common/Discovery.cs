using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Laia.Common;

/// <summary>Network ports LAIA uses. The server installer opens these in Windows Firewall (local network only).</summary>
public static class LaiaPorts
{
    public const int Discovery = 47800;   // UDP: "is there a LAIA server here?"
    public const int Http = 47801;        // TCP: radio audio, status, control page
    public const int SpeechWorker = 47811; // TCP, localhost only: speech engine inside the server
}

/// <summary>A LAIA server found on the local network, or reached by its address (the cloud server).</summary>
public sealed record ServerInfo(string Name, string Machine, string Address, int Port, string Version, string Scheme = "http", string Role = "")
{
    public string BaseUrl => $"{Scheme}://{Address}:{Port}";
}

/// <summary>
/// Which LAIA Server LAIA Sim uses. "Local" is the ATC PC found on the home network, as always.
/// "Cloud" is the shared LAIA Server on the NAS, reached by its address (by default its name, laia-nas).
/// </summary>
public static class ServerChoice
{
    public const string Local = "local";
    public const string Cloud = "cloud";
    public const string DefaultCloudAddress = "laia-nas";

    /// <summary>Reads what the user typed: a name, name:port, or an http(s) address. Null if it isn't usable.</summary>
    public static (string scheme, string host, int port)? ParseAddress(string? text)
    {
        var t = (text ?? "").Trim().TrimEnd('/');
        if (t.Length == 0) return null;
        if (!t.Contains("://")) t = "http://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || u.Host.Length == 0) return null;
        if (u.AbsolutePath != "/" || u.Query.Length > 0) return null;
        var explicitPort = t.IndexOf(':', t.IndexOf("://") + 3) > 0;
        var port = explicitPort ? u.Port : u.Scheme == "https" ? 443 : LaiaPorts.Http;
        return (u.Scheme, u.Host, port);
    }

    /// <summary>The machine name in an address, used to recognise the cloud server when it answers on the network.</summary>
    public static string HostOf(string? address) => ParseAddress(address)?.host ?? "";

    /// <summary>Asks the server at this address "are you there?" over HTTP. Null if nothing answered as LAIA Server.</summary>
    public static async Task<ServerInfo?> ProbeAsync(string? address, TimeSpan timeout, CancellationToken ct = default)
    {
        var a = ParseAddress(address);
        if (a is null) return null;
        var (scheme, host, port) = a.Value;
        try
        {
            using var http = new HttpClient { Timeout = timeout };
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"{scheme}://{host}:{port}/api/status", ct));
            var r = doc.RootElement;
            if (!r.TryGetProperty("app", out var app) || app.GetString() != "LAIA Server") return null;
            var machine = r.TryGetProperty("machine", out var m) ? m.GetString() ?? host : host;
            var version = r.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var role = r.TryGetProperty("role", out var ro) ? ro.GetString() ?? "" : "";
            return new ServerInfo($"LAIA Server on {machine}", machine, host, port, version, scheme, role);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return null; }
    }
}

/// <summary>The JSON a server sends back when asked "are you there?".</summary>
public sealed class DiscoveryReply
{
    public string App { get; set; } = "LAIA";
    public string Name { get; set; } = "LAIA Server";
    public string Machine { get; set; } = "";
    public int Port { get; set; } = LaiaPorts.Http;
    public string Version { get; set; } = "";
    /// <summary>"hub", "learning" or "full" (empty from servers older than 0.1.384).</summary>
    public string Role { get; set; } = "";
}

/// <summary>
/// Finds LAIA servers automatically. The sim side shouts a short question to the whole
/// local network; every LAIA server answers with its name and port. No IP addresses needed.
/// </summary>
public static class Discovery
{
    public const string Query = "LAIA_DISCOVER_V1";

    /// <summary>
    /// The servers that answer as <paramref name="app"/>: "LAIA" for the servers pilots use, "LAIA-Learning" for the
    /// Learning PC (which pilots never connect to, so older LAIA Sims don't see it).
    /// </summary>
    public static async Task<List<ServerInfo>> FindServersAsync(TimeSpan timeout, CancellationToken ct = default, string app = "LAIA")
    {
        var results = new Dictionary<string, ServerInfo>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var payload = Encoding.UTF8.GetBytes(Query);

        foreach (var target in GetTargets())
        {
            try { await udp.SendAsync(payload, payload.Length, new IPEndPoint(target, LaiaPorts.Discovery)); }
            catch { /* some adapters refuse broadcast; ignore */ }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(cts.Token);
                var reply = JsonSerializer.Deserialize<DiscoveryReply>(r.Buffer);
                if (reply is null || reply.App != app) continue;
                var address = r.RemoteEndPoint.Address.ToString();
                var key = string.IsNullOrEmpty(reply.Machine) ? address : reply.Machine;
                // Prefer a real LAN address over loopback when the same machine answers twice.
                if (results.TryGetValue(key, out var existing) && !IPAddress.IsLoopback(IPAddress.Parse(existing.Address)))
                    continue;
                results[key] = new ServerInfo(reply.Name, reply.Machine, address, reply.Port, reply.Version, "http", reply.Role ?? "");
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { /* ICMP noise on Windows; keep listening */ }
            catch (JsonException) { }
        }
        return results.Values.ToList();
    }

    private static IEnumerable<IPAddress> GetTargets()
    {
        var set = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                    set.Add(new IPAddress(b));
                }
            }
        }
        catch { }
        return set;
    }
}
