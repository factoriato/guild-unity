using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild
{
    public sealed class Lobby
    {
        public string Id;
        public string Code;
        public string InviteLink;
        public string State;
        public string HostPlayerId;
        public int MaxPlayers;
        public List<(string playerId, int slot)> Members = new List<(string, int)>();
        public string RelayHost;
        public int RelayPort;
        public string RelayToken;
        public int Slot = -1;

        internal static Lobby From(object o)
        {
            var d = (Dictionary<string, object>)o;
            var l = new Lobby
            {
                Id = (string)d["id"], Code = (string)d["code"], InviteLink = (string)d["invite_link"], State = (string)d["state"],
                HostPlayerId = (string)d["host_player_id"], MaxPlayers = Convert.ToInt32(d["max_players"], CultureInfo.InvariantCulture),
            };
            foreach (Dictionary<string, object> m in (List<object>)d["members"])
                l.Members.Add(((string)m["player_id"], Convert.ToInt32(m["slot"], CultureInfo.InvariantCulture)));
            if (d.TryGetValue("relay", out var r) && r is Dictionary<string, object> rd)
            {
                l.RelayHost = (string)rd["host"];
                l.RelayPort = Convert.ToInt32(rd["port"], CultureInfo.InvariantCulture);
                l.RelayToken = (string)rd["token"];
                l.Slot = Convert.ToInt32(rd["slot"], CultureInfo.InvariantCulture);
            }
            return l;
        }
    }

    /// <summary>Co-op Sessions: lobbies with join codes; play goes through the relay.</summary>
    public sealed class Coop
    {
        readonly GuildClient c;
        internal Coop(GuildClient c) { this.c = c; }

        public Lobby Current { get; private set; }

        public async Task<Lobby> CreateLobbyAsync(int maxPlayers = 4, object metadata = null, CancellationToken ct = default)
        {
            var body = new Dictionary<string, object> { ["max_players"] = maxPlayers };
            if (metadata != null) body["metadata"] = metadata;
            return Current = Lobby.From(await c.SendAsync("POST", "/squire/v1/coop/lobbies", body, true, ct));
        }

        /// <summary>Joins by 6-character code (letters and digits, no 0/O/1/I).</summary>
        public async Task<Lobby> JoinByCodeAsync(string code, CancellationToken ct = default) =>
            Current = Lobby.From(await c.SendAsync("POST", "/squire/v1/coop/join", new Dictionary<string, object> { ["code"] = code.Trim().ToUpperInvariant() }, true, ct));

        public async Task<Lobby> RefreshAsync(CancellationToken ct = default) =>
            Current = Lobby.From(await c.SendAsync("GET", "/squire/v1/coop/lobbies/" + Current.Id, null, true, ct));

        /// <summary>Host only: starts the session; every member gets a relay allocation.</summary>
        public async Task<Lobby> StartAsync(CancellationToken ct = default) =>
            Current = Lobby.From(await c.SendAsync("POST", $"/squire/v1/coop/lobbies/{Current.Id}/start", null, true, ct));

        public async Task KickAsync(string playerId, CancellationToken ct = default) =>
            await c.SendAsync("POST", $"/squire/v1/coop/lobbies/{Current.Id}/kick", new Dictionary<string, object> { ["player_id"] = playerId }, true, ct);

        public async Task LeaveAsync(CancellationToken ct = default)
        {
            if (Current == null) return;
            await c.SendAsync("POST", $"/squire/v1/coop/lobbies/{Current.Id}/leave", null, true, ct);
            Current = null;
        }

        /// <summary>Connects to the relay with the current lobby's allocation.</summary>
        public RelayConnection Connect()
        {
            if (Current?.RelayToken == null) throw new InvalidOperationException("Start the lobby (or refresh it after the host starts) to get a relay allocation.");
            var conn = new RelayConnection(Current.RelayHost, Current.RelayPort);
            conn.Bind(Current.RelayToken);
            return conn;
        }
    }

    /// <summary>
    /// A UDP connection to the Co-op relay (TECH_SPEC §11). Packets are
    /// received on a background thread; call Poll() from the game loop to
    /// raise events on the main thread.
    /// </summary>
    public sealed class RelayConnection : IDisposable
    {
        public const byte Broadcast = 0xFF;
        public const byte NoSlot = 0xFE;
        public const int MaxPayload = 1200;
        const ushort Magic = 0x4752;
        const byte TBind = 1, TBound = 2, TData = 3, TPing = 4, TPong = 5, TJoined = 6, TLeft = 7, THost = 8, TLeave = 9, TError = 10;

        readonly UdpClient udp;
        readonly ConcurrentQueue<byte[]> inbox = new ConcurrentQueue<byte[]>();
        readonly Thread reader;
        volatile bool closed;
        uint seq;
        long pingSentTicks;

        public int Slot { get; private set; } = -1;
        public int HostSlot { get; private set; } = -1;
        public bool IsHost => Slot >= 0 && Slot == HostSlot;
        public bool Bound => Slot >= 0;
        public float RttMs { get; private set; }
        public HashSet<int> Peers { get; } = new HashSet<int>();

        public event Action Connected;
        public event Action<int, byte[]> DataReceived;
        public event Action<int> PeerJoined;
        public event Action<int> PeerLeft;
        public event Action<int> HostChanged;
        public event Action<string> Error;

        public RelayConnection(string host, int port)
        {
            udp = new UdpClient();
            udp.Connect(host, port);
            reader = new Thread(ReadLoop) { IsBackground = true, Name = "Guild relay" };
            reader.Start();
        }

        internal void Bind(string token) => Send(TBind, Broadcast, Encoding.UTF8.GetBytes(token));

        /// <summary>Sends a payload (≤ 1,200 bytes) to one slot, or to everyone else with Broadcast.</summary>
        public void Send(int toSlot, byte[] payload)
        {
            if (payload.Length > MaxPayload) throw new ArgumentException("Relay payloads are limited to 1,200 bytes.");
            Send(TData, (byte)toSlot, payload);
        }

        void Send(byte type, byte to, byte[] body)
        {
            if (closed) return;
            var b = new byte[12 + (body?.Length ?? 0)];
            b[0] = (byte)(Magic & 0xFF); b[1] = (byte)(Magic >> 8); b[2] = 1; b[3] = type;
            b[4] = Slot >= 0 ? (byte)Slot : NoSlot; b[5] = to;
            var s = ++seq;
            b[8] = (byte)s; b[9] = (byte)(s >> 8); b[10] = (byte)(s >> 16); b[11] = (byte)(s >> 24);
            if (body != null) Buffer.BlockCopy(body, 0, b, 12, body.Length);
            try { udp.Send(b, b.Length); } catch (SocketException) { }
        }

        /// <summary>Measures RTT to the relay; the PONG updates RttMs.</summary>
        public void Ping()
        {
            pingSentTicks = DateTime.UtcNow.Ticks;
            Send(TPing, Broadcast, BitConverter.GetBytes(pingSentTicks));
        }

        void ReadLoop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (!closed)
            {
                try { inbox.Enqueue(udp.Receive(ref any)); }
                catch (SocketException) { if (closed) return; }
                catch (ObjectDisposedException) { return; }
            }
        }

        /// <summary>Handles received packets and raises events. Call once per frame.</summary>
        public void Poll()
        {
            while (inbox.TryDequeue(out var p))
            {
                if (p.Length < 12 || p[0] != (byte)(Magic & 0xFF) || p[1] != (byte)(Magic >> 8)) continue;
                var type = p[3];
                var from = p[4];
                var body = new byte[p.Length - 12];
                Buffer.BlockCopy(p, 12, body, 0, body.Length);
                switch (type)
                {
                    case TBound:
                        Slot = body[0];
                        HostSlot = body[1];
                        for (var i = 0; i < body[2]; i++) if (body[3 + i] != Slot) Peers.Add(body[3 + i]);
                        Connected?.Invoke();
                        break;
                    case TData: DataReceived?.Invoke(from, body); break;
                    case TPing: Send(TPong, Broadcast, body); break; // relay keepalive
                    case TPong:
                        if (body.Length >= 8) RttMs = (float)TimeSpan.FromTicks(DateTime.UtcNow.Ticks - BitConverter.ToInt64(body, 0)).TotalMilliseconds;
                        break;
                    case TJoined: Peers.Add(body[0]); PeerJoined?.Invoke(body[0]); break;
                    case TLeft: Peers.Remove(body[0]); PeerLeft?.Invoke(body[0]); break;
                    case THost: HostSlot = body[0]; HostChanged?.Invoke(HostSlot); break;
                    case TError: Error?.Invoke(Encoding.UTF8.GetString(body)); break;
                }
            }
        }

        public void Dispose()
        {
            if (closed) return;
            Send(TLeave, Broadcast, null);
            closed = true;
            udp.Close();
        }
    }
}
