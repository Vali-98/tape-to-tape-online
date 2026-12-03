#if HAS_INTEROP
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using T2TOnline.Core.Diagnostics;
using T2TOnline.Core.Protocol;
using T2TOnline.Core.Session;

namespace T2TOnline.Plugin.Online;

internal delegate bool DirectMessageHandler(ulong peer, Channel channel, ReadOnlySpan<byte> payload);

/// <summary>
/// A deliberately small direct transport for private LAN sessions. One TCP connection carries the
/// existing realtime, events and bulk channels; the protocol still decides what each payload means.
/// </summary>
internal sealed class DirectNetwork : ISessionTransport, IDisposable
{
    private const string Magic = "T2TDIR02";
    private readonly Dictionary<Guid, ulong> _identities = new();
    private const int MaxFrameBytes = 8 * 1024 * 1024;
    private const int MaxQueuedBytes = 16 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly ConcurrentQueue<DirectMessage> _received = new();
    private readonly Dictionary<ulong, DirectConnection> _peers = new();
    private readonly Dictionary<ulong, string> _names = new();
    private readonly HashSet<ulong> _connecting = new();
    private readonly Dictionary<ulong, long> _generations = new();
    private long _nextGeneration;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private Task? _accepting;
    private ulong _nextPeer = 2;
    public bool HasHostConnection
    {
        get { lock (_gate) { return _peers.ContainsKey(1); } }
    }

    /// <summary>The host is always 1; a client receives its id from the host.</summary>
    public ulong SelfId { get; private set; }

    /// <summary>Developer simulated disconnect.</summary>
    public bool Cut { get; set; }

    /// <summary>True after hosting starts, or after a client handshake finishes.</summary>
    public bool Active { get; private set; }

    /// <summary>The first connection/listener failure, for the UI.</summary>
    public string Problem { get; private set; } = string.Empty;

    /// <summary>Starts a host on every local interface. Firewall rules decide whether LAN may reach it.</summary>
    public void Host(int port)
    {
        if (Active || _listener != null)
        {
            throw new InvalidOperationException("A direct network is already active.");
        }

        SelfId = 1;
        _names[SelfId] = Startup.ModSettings.DirectName;
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        Active = true;
        _accepting = Task.Run(AcceptLoop);
    }

    /// <summary>Connects to a LAN host and performs the small direct handshake.</summary>
    public async Task ConnectAsync(string host, int port, string name)
    {
        if (Active || _listener != null)
        {
            throw new InvalidOperationException("A direct network is already active.");
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(host, port, handshake.Token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            await WriteHandshakeAsync(stream, name, handshake.Token).ConfigureAwait(false);
            byte[] reply = new byte[8];
            await ReadExactlyAsync(stream, reply, handshake.Token).ConfigureAwait(false);
            ulong self = BinaryPrimitives.ReadUInt64LittleEndian(reply);
            if (self < 2)
            {
                throw new InvalidDataException("The direct host returned an invalid player id.");
            }

            SelfId = self;
            _names[SelfId] = name;
            _names[1] = "Host";
            Add(new DirectConnection(1, client, _received, Remove, _stop.Token));
            Active = true;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>A snapshot of the connected peer ids, including this PC.</summary>
    public ulong[] Members
    {
        get
        {
            lock (_gate)
            {
                return _peers.Keys.Append(SelfId).Where(id => id != 0).Distinct().OrderBy(id => id).ToArray();
            }
        }
    }

    /// <summary>The cleaned cosmetic name supplied by a peer.</summary>
    public string NameOf(ulong peer)
    {
        lock (_gate)
        {
            return _names.TryGetValue(peer, out string? name) ? name : $"Player {peer}";
        }
    }

    /// <inheritdoc />
    public bool Send(ulong peer, Channel channel, ReadOnlySpan<byte> message)
    {
        DirectConnection? connection;
        lock (_gate)
        {
            _peers.TryGetValue(peer, out connection);
        }

        return !Cut && connection != null && connection.Send(channel, message);
    }

    /// <summary>Hands at most <paramref name="maximum"/> queued messages to the game thread.</summary>
    public int Drain(Channel channel, DirectMessageHandler handler, int maximum)
    {
        int handled = 0;
        var later = new List<DirectMessage>();
        while (handled < maximum && _received.TryDequeue(out DirectMessage message))
        {
            if (message.Channel != channel)
            {
                later.Add(message);
                continue;
            }

            bool current;
            lock (_gate)
            {
                current = _generations.GetValueOrDefault(message.Peer) == message.Generation && _peers.ContainsKey(message.Peer);
            }

            if (!Cut && current) _ = handler(message.Peer, message.Channel, message.Payload);
            handled++;
        }

        foreach (DirectMessage message in later)
        {
            _received.Enqueue(message);
        }

        return handled;
    }

    private async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested && _listener != null)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                client.NoDelay = true;
                _ = Task.Run(() => Accept(client));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Problem = $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    private async Task Accept(TcpClient client)
    {
        ulong reserved = 0;
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            NetworkStream stream = client.GetStream();
            (string name, Guid identity) = await ReadHandshakeAsync(stream, handshake.Token).ConfigureAwait(false);
            ulong peer;
            lock (_gate)
            {
                if (!_identities.TryGetValue(identity, out peer))
                {
                    peer = _nextPeer++;
                    _identities.Add(identity, peer);
                }
                else if (_peers.ContainsKey(peer) || _connecting.Contains(peer))
                {
                    throw new InvalidDataException("This player is already connected.");
                }
                _names[peer] = name;
                _connecting.Add(peer);
                reserved = peer;
            }

            byte[] reply = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(reply, peer);
            await stream.WriteAsync(reply, handshake.Token).ConfigureAwait(false);
            Add(new DirectConnection(peer, client, _received, Remove, _stop.Token));
        }
        catch
        {
            client.Dispose();
        }
        finally
        {
            lock (_gate) { _connecting.Remove(reserved); }
        }
    }

    private void Add(DirectConnection connection)
    {
        lock (_gate)
        {
            _peers.Add(connection.Peer, connection);
            connection.Generation = ++_nextGeneration;
            _generations[connection.Peer] = connection.Generation;
        }

        connection.Start();
    }

    private void Remove(DirectConnection connection)
    {
        lock (_gate)
        {
            if (_peers.TryGetValue(connection.Peer, out DirectConnection? current) && ReferenceEquals(current, connection))
            {
                _peers.Remove(connection.Peer);
                if (SelfId != 1) Active = false;
            }
        }
    }

    private static async Task WriteHandshakeAsync(NetworkStream stream, string name, CancellationToken stop)
    {
        byte[] clean = Encoding.UTF8.GetBytes(SafeText.Clean(name, LobbyBoardMessage.MaxNameBytes));
        byte[] header = new byte[Magic.Length + 2];
        Encoding.ASCII.GetBytes(Magic).CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(Magic.Length), (ushort)clean.Length);
        await stream.WriteAsync(header, stop).ConfigureAwait(false);
        await stream.WriteAsync(clean, stop).ConfigureAwait(false);
        await stream.WriteAsync(Startup.ModSettings.DirectPlayerId.ToByteArray(), stop).ConfigureAwait(false);
    }

    private static async Task<(string Name, Guid Identity)> ReadHandshakeAsync(NetworkStream stream, CancellationToken stop)
    {
        byte[] header = new byte[Magic.Length + 2];
        await ReadExactlyAsync(stream, header, stop).ConfigureAwait(false);
        if (!header.AsSpan(0, Magic.Length).SequenceEqual(Encoding.ASCII.GetBytes(Magic)))
        {
            throw new InvalidDataException("Not a T2T direct connection.");
        }

        int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(Magic.Length));
        if (length is < 1 or > LobbyBoardMessage.MaxNameBytes)
        {
            throw new InvalidDataException("The direct player name is invalid.");
        }

        byte[] bytes = new byte[length];
        await ReadExactlyAsync(stream, bytes, stop).ConfigureAwait(false);
        byte[] identity = new byte[16];
        await ReadExactlyAsync(stream, identity, stop).ConfigureAwait(false);
        if (new Guid(identity) == Guid.Empty)
        {
            throw new InvalidDataException("Missing direct player identity.");
        }
        return (SafeText.Clean(Encoding.UTF8.GetString(bytes), LobbyBoardMessage.MaxNameBytes), new Guid(identity));
    }

    private static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken stop)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int next = await stream.ReadAsync(buffer[read..], stop).ConfigureAwait(false);
            if (next == 0)
            {
                throw new EndOfStreamException();
            }

            read += next;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        _listener?.Stop();
        lock (_gate)
        {
            foreach (DirectConnection connection in _peers.Values)
            {
                connection.Dispose();
            }

            _peers.Clear();
        }

        Active = false;
        _stop.Dispose();
    }

    private readonly record struct DirectMessage(ulong Peer, long Generation, Channel Channel, byte[] Payload);

    private bool _disposed;

    private sealed class DirectConnection : IDisposable
    {
        private readonly TcpClient _client;
        private readonly ConcurrentQueue<DirectMessage> _received;
        private readonly ConcurrentQueue<byte[]> _outgoing = new();
        private readonly SemaphoreSlim _ready = new(0);
        private readonly Action<DirectConnection> _closed;
        private readonly CancellationToken _stop;
        private readonly CancellationTokenSource _connectionStop;
        private int _disposed;
        private int _queuedBytes;

        public DirectConnection(ulong peer, TcpClient client, ConcurrentQueue<DirectMessage> received, Action<DirectConnection> closed, CancellationToken stop)
        {
            Peer = peer;
            _client = client;
            _received = received;
            _closed = closed;
            _connectionStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _stop = _connectionStop.Token;
        }

        public ulong Peer { get; }
        public long Generation { get; set; }

        public void Start()
        {
            _ = Task.Run(ReadLoop);
            _ = Task.Run(WriteLoop);
        }

        public bool Send(Channel channel, ReadOnlySpan<byte> payload)
        {
            if (payload.Length > MaxFrameBytes || Volatile.Read(ref _queuedBytes) + payload.Length + 5 > MaxQueuedBytes)
            {
                return false;
            }

            byte[] frame = new byte[payload.Length + 5];
            frame[0] = (byte)channel;
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), payload.Length);
            payload.CopyTo(frame.AsSpan(5));
            Interlocked.Add(ref _queuedBytes, frame.Length);
            _outgoing.Enqueue(frame);
            _ready.Release();
            return true;
        }

        private async Task ReadLoop()
        {
            try
            {
                NetworkStream stream = _client.GetStream();
                byte[] header = new byte[5];
                while (!_stop.IsCancellationRequested)
                {
                    await ReadExactlyAsync(stream, header, _stop).ConfigureAwait(false);
                    var channel = (Channel)header[0];
                    int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
                    if (channel is not (Channel.Realtime or Channel.Events or Channel.Bulk) || length is < 0 or > MaxFrameBytes)
                    {
                        throw new InvalidDataException("Invalid direct message frame.");
                    }

                    byte[] payload = new byte[length];
                    await ReadExactlyAsync(stream, payload, _stop).ConfigureAwait(false);
                    _received.Enqueue(new DirectMessage(Peer, Generation, channel, payload));
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                Dispose();
                _closed(this);
            }
        }

        private async Task WriteLoop()
        {
            try
            {
                NetworkStream stream = _client.GetStream();
                while (!_stop.IsCancellationRequested)
                {
                    await _ready.WaitAsync(_stop).ConfigureAwait(false);
                    while (_outgoing.TryDequeue(out byte[]? frame))
                    {
                        Interlocked.Add(ref _queuedBytes, -frame.Length);
                        await stream.WriteAsync(frame, _stop).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _connectionStop.Cancel();
            _client.Dispose();
            _connectionStop.Dispose();
        }
    }
}
#endif
