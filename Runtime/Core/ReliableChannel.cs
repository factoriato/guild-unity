using System;
using System.Collections.Generic;

namespace Factoriato.Guild
{
    /// <summary>
    /// Reliable, ordered delivery with fragmentation over the relay's raw
    /// UDP, one instance per remote peer. Unreliable messages pass through.
    /// Frames (inside relay DATA payloads):
    ///   0 | payload                                   unreliable
    ///   1 | seq u16 | frag u8 | count u8 | data        reliable fragment
    ///   2 | seq u16                                    ack
    /// </summary>
    public sealed class ReliableChannel
    {
        public const int MaxFragment = 1100;
        public const int MaxMessage = 255 * MaxFragment;
        readonly Action<byte[]> output;
        readonly Action<byte[]> deliver;
        ushort nextSend;
        ushort nextDeliver;
        readonly Dictionary<ushort, Pending> pending = new Dictionary<ushort, Pending>();
        readonly Dictionary<ushort, byte[]> received = new Dictionary<ushort, byte[]>();
        readonly List<byte[]> assembling = new List<byte[]>();
        public TimeSpan Rto = TimeSpan.FromMilliseconds(150);
        public int MaxRetries = 100;
        public bool Failed { get; private set; }
        public int Unacked => pending.Count;

        sealed class Pending
        {
            public byte[] Frame;
            public DateTime SentAt;
            public int Tries;
        }

        public ReliableChannel(Action<byte[]> output, Action<byte[]> deliver)
        {
            this.output = output;
            this.deliver = deliver;
        }

        public void Send(byte[] data, bool reliable, DateTime now)
        {
            if (!reliable)
            {
                if (data.Length + 1 > RelayConnection.MaxPayload) throw new ArgumentException("Unreliable messages are limited to 1,199 bytes; send larger ones reliably.");
                var f = new byte[data.Length + 1];
                Buffer.BlockCopy(data, 0, f, 1, data.Length);
                output(f);
                return;
            }
            if (data.Length > MaxMessage) throw new ArgumentException("Reliable messages are limited to " + MaxMessage + " bytes.");
            var count = Math.Max(1, (data.Length + MaxFragment - 1) / MaxFragment);
            for (var i = 0; i < count; i++)
            {
                var off = i * MaxFragment;
                var len = Math.Min(MaxFragment, data.Length - off);
                var f = new byte[5 + len];
                var seq = nextSend++;
                f[0] = 1; f[1] = (byte)seq; f[2] = (byte)(seq >> 8); f[3] = (byte)i; f[4] = (byte)count;
                Buffer.BlockCopy(data, off, f, 5, len);
                pending[seq] = new Pending { Frame = f, SentAt = now, Tries = 1 };
                output(f);
            }
        }

        public void Receive(byte[] frame)
        {
            if (frame.Length == 0) return;
            switch (frame[0])
            {
                case 0:
                    var d = new byte[frame.Length - 1];
                    Buffer.BlockCopy(frame, 1, d, 0, d.Length);
                    deliver(d);
                    return;
                case 2:
                    if (frame.Length >= 3) pending.Remove((ushort)(frame[1] | frame[2] << 8));
                    return;
                case 1:
                    if (frame.Length < 5) return;
                    var seq = (ushort)(frame[1] | frame[2] << 8);
                    output(new byte[] { 2, frame[1], frame[2] }); // always ack, also duplicates
                    if ((short)(seq - nextDeliver) < 0 || received.ContainsKey(seq)) return; // already delivered or buffered
                    received[seq] = frame;
                    while (received.TryGetValue(nextDeliver, out var f))
                    {
                        received.Remove(nextDeliver);
                        nextDeliver++;
                        var part = new byte[f.Length - 5];
                        Buffer.BlockCopy(f, 5, part, 0, part.Length);
                        assembling.Add(part);
                        if (f[3] == f[4] - 1)
                        {
                            var total = 0;
                            foreach (var p in assembling) total += p.Length;
                            var msg = new byte[total];
                            var o = 0;
                            foreach (var p in assembling) { Buffer.BlockCopy(p, 0, msg, o, p.Length); o += p.Length; }
                            assembling.Clear();
                            deliver(msg);
                        }
                    }
                    return;
            }
        }

        /// <summary>Retransmits unacknowledged fragments. Call every frame.</summary>
        public void Tick(DateTime now)
        {
            foreach (var p in pending.Values)
            {
                if (now - p.SentAt < Rto) continue;
                if (++p.Tries > MaxRetries) { Failed = true; return; }
                p.SentAt = now;
                output(p.Frame);
            }
        }
    }
}
