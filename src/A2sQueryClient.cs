using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace CrosshairMarker;

internal sealed record A2sReply(double? Milliseconds, string Name, int? GamePort, string MapName = "", int? Players = null, int? Capacity = null);

internal sealed class A2sQueryClient : IDisposable
{
    private static readonly byte[] Request = [255, 255, 255, 255, 0x54, .. Encoding.ASCII.GetBytes("Source Engine Query\0")];
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private readonly IPEndPoint endpoint;
    private readonly IPAddress local;
    private UdpClient udp;
    private double? previousRtt;

    public A2sQueryClient(IPEndPoint endpoint, IPAddress local)
    {
        this.endpoint = endpoint;
        this.local = local;
        udp = OpenSocket();
    }

    private UdpClient OpenSocket()
    {
        var socket = new UdpClient(new IPEndPoint(local, 0));
        try { socket.Connect(endpoint); }
        catch
        {
            socket.Dispose();
            throw;
        }
        return socket;
    }

    public void Dispose() => udp.Dispose();

    private void ReplaceSocket()
    {
        // Bind before closing so packets for the previous local port cannot enter the new queue.
        var replacement = OpenSocket();
        udp.Dispose();
        udp = replacement;
        previousRtt = null;
    }

    internal static bool SuspiciousRtt(double elapsed, double previous) =>
        (elapsed < 1 && previous >= 1) || (elapsed < 10 && elapsed < previous / 5);

    public async Task<A2sReply> QueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A2S_INFO has no request ID. Anything queued before the send is stale.
        if (udp.Client.Poll(0, SelectMode.SelectRead)) ReplaceSocket();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(1400);
        var (packet, elapsed) = await ExchangeAsync(deadline.Token);
        if (previousRtt is { } previous && SuspiciousRtt(elapsed, previous))
        {
            // A duplicate may also arrive just after SendAsync. Retry once within
            // the same deadline, discarding both its timing and its metadata.
            ReplaceSocket();
            (packet, elapsed) = await ExchangeAsync(deadline.Token);
        }

        // A new flow supplies metadata and a reference only. Consecutive genuine
        // sub-millisecond replies on a local network are still measurable.
        var reply = Parse(packet, previousRtt.HasValue ? elapsed : null);
        previousRtt = elapsed;
        return reply;
    }

    private async Task<(byte[] Packet, double Elapsed)> ExchangeAsync(CancellationToken token)
    {
        byte[] request = Request;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // Measure one round trip, excluding earlier challenge exchanges.
            var start = Stopwatch.GetTimestamp();
            await udp.SendAsync(request, token);
            var packet = (await udp.ReceiveAsync(token)).Buffer;
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (packet.Length == 9 && packet.AsSpan(0, 5).SequenceEqual(new byte[] { 255, 255, 255, 255, 0x41 }))
            {
                request = [.. Request, .. packet.AsSpan(5, 4)];
                continue;
            }
            return (packet, elapsed);
        }
        throw new InvalidDataException("Повторяющийся challenge A2S");
    }

    internal static A2sReply Parse(byte[] packet, double? elapsed)
    {
        if (packet.Length < 7 || !packet.AsSpan(0, 5).SequenceEqual(new byte[] { 255, 255, 255, 255, 0x49 }))
            throw new InvalidDataException("Не поддерживаемый или разделённый ответ A2S_INFO");
        var position = 6;
        string ReadString()
        {
            var end = Array.IndexOf(packet, (byte)0, position);
            if (end < 0) throw new InvalidDataException("Неполный ответ A2S_INFO");
            var value = Encoding.UTF8.GetString(packet, position, end - position);
            position = end + 1;
            return value;
        }
        var name = ReadString();
        var mapName = ReadString();
        var folder = ReadString();
        ReadString();
        if (!string.Equals(folder, "dayz", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Query-порт принадлежит другой игре");
        var counts = position + 2;
        position += 9; // AppID, players, max players, bots, type, environment, visibility, VAC
        if (position >= packet.Length) throw new InvalidDataException("Неполный ответ A2S_INFO");
        ReadString(); // version
        int? gamePort = null;
        if (position < packet.Length && (packet[position++] & 0x80) != 0)
        {
            if (position + 2 > packet.Length) throw new InvalidDataException("Неполный EDF-порт");
            gamePort = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(position, 2));
        }
        return new A2sReply(elapsed, name, gamePort, mapName, packet[counts], packet[counts+1]);
    }

    internal static List<int> PortsFromSteam(JsonElement root, IPEndPoint game)
    {
        var ports = new List<int>();
        if (!root.TryGetProperty("response", out var response) || !response.TryGetProperty("servers", out var servers)) return ports;
        foreach (var server in servers.EnumerateArray())
        {
            if (!server.TryGetProperty("gameport", out var gamePort) || gamePort.GetInt32() != game.Port) continue;
            if (server.TryGetProperty("addr", out var address) && address.GetString() is { } addressText && IPEndPoint.TryParse(addressText, out var ep)
                && ep.Address.Equals(game.Address)) ports.Add(ep.Port);
        }
        return ports.Distinct().ToList();
    }

    public static async Task<List<int>> FindPortsAsync(IPEndPoint game, CancellationToken token)
    {
        try
        {
            using var reply = await Http.GetAsync("https://api.steampowered.com/ISteamApps/GetServersAtAddress/v1/?addr=" + game.Address, token);
            reply.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(token));
            return PortsFromSteam(json.RootElement, game);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or FormatException)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
    }
}
