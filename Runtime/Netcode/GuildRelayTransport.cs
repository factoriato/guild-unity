#if GUILD_NETCODE
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Factoriato.Guild
{
    /// <summary>
    /// Netcode for GameObjects transport over the Guild Co-op relay. The lobby
    /// host runs StartHost(); members run StartClient(). Reliable deliveries use
    /// ReliableChannel (acks, retransmits, ordering, fragmentation).
    /// NGO client IDs on the host are relay slot + 1 (0 is the server).
    /// </summary>
    [AddComponentMenu("Guild/Guild Relay Transport")]
    public sealed class GuildRelayTransport : NetworkTransport
    {
        RelayConnection relay;
        readonly Dictionary<int, ReliableChannel> channels = new Dictionary<int, ReliableChannel>();
        readonly Queue<(NetworkEvent ev, ulong id, ArraySegment<byte> data)> events = new Queue<(NetworkEvent, ulong, ArraySegment<byte>)>();
        bool isServer;

        public override ulong ServerClientId => 0;

        public override void Initialize(NetworkManager networkManager = null) { }

        public override bool StartServer()
        {
            isServer = true;
            return Connect();
        }

        public override bool StartClient()
        {
            isServer = false;
            return Connect();
        }

        bool Connect()
        {
            try { relay = Guild.ConnectRelay(); }
            catch (Exception e)
            {
                Debug.LogError("[Guild] Relay: " + e.Message);
                return false;
            }
            relay.Connected += () =>
            {
                if (isServer) foreach (var p in relay.Peers) Join(p);
                else if (!relay.IsHost) events.Enqueue((NetworkEvent.Connect, ServerClientId, default));
            };
            relay.PeerJoined += p => { if (isServer) Join(p); };
            relay.PeerLeft += p =>
            {
                channels.Remove(p);
                if (isServer) events.Enqueue((NetworkEvent.Disconnect, (ulong)p + 1, default));
                else if (p == relay.HostSlot) events.Enqueue((NetworkEvent.Disconnect, ServerClientId, default));
            };
            relay.HostChanged += h =>
            {
                // NGO has no host migration: tell the game, which decides (re-host or return to the lobby).
                Debug.Log("[Guild] Relay host moved to slot " + h);
                if (!isServer) events.Enqueue((NetworkEvent.Disconnect, ServerClientId, default));
            };
            relay.DataReceived += (from, frame) => Channel(from).Receive(frame);
            relay.Error += e => events.Enqueue((NetworkEvent.TransportFailure, isServer ? 0UL : ServerClientId, default));
            return true;
        }

        void Join(int slot)
        {
            Channel(slot);
            events.Enqueue((NetworkEvent.Connect, (ulong)slot + 1, default));
        }

        ReliableChannel Channel(int slot)
        {
            if (!channels.TryGetValue(slot, out var ch))
            {
                var id = isServer ? (ulong)slot + 1 : ServerClientId;
                ch = new ReliableChannel(f => relay.Send(slot, f), m => events.Enqueue((NetworkEvent.Data, id, new ArraySegment<byte>(m))));
                channels[slot] = ch;
            }
            return ch;
        }

        int SlotOf(ulong clientId) => isServer ? (int)clientId - 1 : relay.HostSlot;

        public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery delivery)
        {
            if (relay == null || !relay.Bound) return;
            var data = new byte[payload.Count];
            Buffer.BlockCopy(payload.Array, payload.Offset, data, 0, payload.Count);
            var reliable = delivery != NetworkDelivery.Unreliable && delivery != NetworkDelivery.UnreliableSequenced;
            if (!reliable && data.Length > RelayConnection.MaxPayload - 1) reliable = true;
            Channel(SlotOf(clientId)).Send(data, reliable, DateTime.UtcNow);
        }

        public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload, out float receiveTime)
        {
            receiveTime = Time.realtimeSinceStartup;
            var now = DateTime.UtcNow;
            foreach (var ch in channels.Values) ch.Tick(now);
            if (events.Count > 0)
            {
                var e = events.Dequeue();
                clientId = e.id;
                payload = e.data;
                return e.ev;
            }
            clientId = 0;
            payload = default;
            return NetworkEvent.Nothing;
        }

        public override ulong GetCurrentRtt(ulong clientId) => relay == null ? 0 : (ulong)relay.RttMs;

        public override void DisconnectRemoteClient(ulong clientId) => channels.Remove(SlotOf(clientId));

        public override void DisconnectLocalClient() => Shutdown();

        public override void Shutdown()
        {
            if (relay != null) Guild.DisconnectRelay(relay);
            relay = null;
            channels.Clear();
            events.Clear();
        }
    }
}
#endif
