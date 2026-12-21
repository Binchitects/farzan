// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Sockets;
using System.Text;
using Llm.Core.Data;
using Llm.Core.Pipelines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Pipelines;

/// <summary>Where syslog is heard: the port (0: not at all), set by <c>Feeds:SyslogPort</c> (UDP and TCP, one message a line).</summary>
public sealed class SyslogOptions
{
    public int Port { get; set; }
}

/// <summary>
/// Hears syslog on one port (UDP datagrams and TCP lines) and hands each message to the feeds that list the sender's address.
/// A message from an address no feed lists is dropped at once; nothing is kept but what the pipelines keep.
/// </summary>
public sealed partial class SyslogListener(IOptions<SyslogOptions> options, IServiceScopeFactory scopes, ILogger<SyslogListener> logger) : BackgroundService
{
    private const int MostLine = 64 * 1024;
    private const int MostConnections = 200;
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(15);
    private List<(Guid Id, List<string> From)> _feeds = [];
    private DateTimeOffset _loaded;
    private readonly SemaphoreSlim _connections = new(MostConnections);
    private readonly Dictionary<Guid, List<string>> _pending = [];
    private readonly Lock _gate = new();

    [LoggerMessage(Level = LogLevel.Information, Message = "Hearing syslog on port {Port} (UDP and TCP).")]
    private static partial void Hearing(ILogger logger, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The syslog listener could not start on port {Port}.")]
    private static partial void CouldNotStart(ILogger logger, int port, Exception ex);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var port = options.Value.Port;
        if (port is <= 0 or > 65535)
        {
            return;
        }
        try
        {
            var v6 = Socket.OSSupportsIPv6;
            using var udp = new UdpClient(v6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
            if (v6)
            {
                udp.Client.DualMode = true;
            }
            udp.Client.Bind(new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, port));
            var tcp = v6 ? TcpListener.Create(port) : new TcpListener(IPAddress.Any, port);
            tcp.Start(128);
            Hearing(logger, port);
            await Task.WhenAll(ReceiveUdpAsync(udp, stoppingToken), AcceptAsync(tcp, stoppingToken), FlushAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (SocketException ex)
        {
            CouldNotStart(logger, port, ex);
        }
    }

    private async Task ReceiveUdpAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var got = await udp.ReceiveAsync(ct);
            foreach (var line in Encoding.UTF8.GetString(got.Buffer).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                await TakeAsync(got.RemoteEndPoint.Address, line.TrimEnd('\r'), ct);
            }
        }
    }

    private async Task AcceptAsync(TcpListener tcp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var client = await tcp.AcceptTcpClientAsync(ct);
            if (!await _connections.WaitAsync(0, ct))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await ReadAsync(client, ct);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
                finally
                {
                    client.Dispose();
                    _connections.Release();
                }
            }, ct);
        }
    }

    private async Task ReadAsync(TcpClient client, CancellationToken ct)
    {
        var from = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        if (from is null || await Feeding(from, ct) is { Count: 0 })
        {
            return;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, false, 8192);
        var buffer = new char[MostLine];
        var line = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(), limit.Token)) > 0)
        {
            for (var i = 0; i < n; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    await TakeAsync(from, line.ToString().TrimEnd('\r'), ct);
                    line.Clear();
                }
                else if (line.Length < MostLine)
                {
                    line.Append(ch);
                }
            }
        }
        if (line.Length > 0)
        {
            await TakeAsync(from, line.ToString(), ct);
        }
    }

    private async Task<List<Guid>> Feeding(IPAddress from, CancellationToken ct)
    {
        if (clock() - _loaded > Refresh)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.Feeds.AsNoTracking().Where(f => f.Enabled && f.Kind == Feed.Syslog).Select(f => new { f.Id, f.Spec }).ToListAsync(ct);
            _feeds = [.. rows.Select(r => (r.Id, FeedSpec.Read(r.Spec).From))];
            _loaded = clock();
        }
        return [.. _feeds.Where(f => FeedSpec.Within(from, f.From)).Select(f => f.Id)];
    }

    private static DateTimeOffset clock() => DateTimeOffset.UtcNow;

    private async Task TakeAsync(IPAddress from, string line, CancellationToken ct)
    {
        if (line.Length == 0)
        {
            return;
        }
        foreach (var id in await Feeding(from, ct))
        {
            lock (_gate)
            {
                if (!_pending.TryGetValue(id, out var list))
                {
                    _pending[id] = list = [];
                }
                // A flood is dropped here rather than held in memory.
                if (list.Count < 20_000)
                {
                    list.Add(line.Length > MostLine ? line[..MostLine] : line);
                }
            }
        }
    }

    /// <summary>Every second, what was heard is handed to each feed's pipelines in one batch.</summary>
    private async Task FlushAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            Dictionary<Guid, List<string>> taken;
            lock (_gate)
            {
                taken = new Dictionary<Guid, List<string>>(_pending);
                _pending.Clear();
            }
            foreach (var (id, lines) in taken)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (await db.Feeds.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) is not { } feed)
                {
                    continue;
                }
                var (sent, note) = await scope.ServiceProvider.GetRequiredService<FeedFanout>().SendAsync(feed, lines, ct);
                await db.Feeds.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.LastRunAt, DateTimeOffset.UtcNow)
                    .SetProperty(f => f.LastLines, sent).SetProperty(f => f.TotalLines, f => f.TotalLines + sent).SetProperty(f => f.LastError, note), ct);
            }
        }
    }
}
