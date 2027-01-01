using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Factoriato.Guild.Tests
{
    public class ReliableTests
    {
        // Two channels wired through a lossy, reordering link.
        sealed class Link
        {
            readonly Random rnd = new Random(42);
            public readonly List<(bool toB, byte[] f)> InFlight = new List<(bool, byte[])>();
            public double Loss;
            public ReliableChannel A, B;
            public readonly List<byte[]> AtB = new List<byte[]>();
            public Link()
            {
                A = new ReliableChannel(f => InFlight.Add((true, f)), _ => { });
                B = new ReliableChannel(f => InFlight.Add((false, f)), m => AtB.Add(m));
            }
            public void Pump()
            {
                var batch = InFlight.OrderBy(_ => rnd.Next()).ToList(); // reorder
                InFlight.Clear();
                foreach (var (toB, f) in batch)
                {
                    if (rnd.NextDouble() < Loss) continue;
                    (toB ? B : A).Receive(f);
                }
            }
        }

        [Fact]
        public void DeliversInOrderDespiteLossAndReordering()
        {
            var l = new Link { Loss = 0.3 };
            var now = new DateTime(2027, 1, 1);
            var sent = new List<byte[]>();
            for (var i = 0; i < 50; i++)
            {
                var msg = new byte[i % 5 == 0 ? 3000 : 20]; // some need 3 fragments
                new Random(i).NextBytes(msg);
                sent.Add(msg);
                l.A.Send(msg, true, now);
            }
            for (var round = 0; round < 200 && l.AtB.Count < sent.Count; round++)
            {
                l.Pump();
                now = now.AddMilliseconds(200);
                l.A.Tick(now);
                l.B.Tick(now);
            }
            Assert.Equal(sent.Count, l.AtB.Count);
            for (var i = 0; i < sent.Count; i++) Assert.Equal(sent[i], l.AtB[i]);
            l.Pump(); l.Pump();
            for (var i = 0; i < 20 && l.A.Unacked > 0; i++) { now = now.AddMilliseconds(200); l.A.Tick(now); l.Pump(); }
            Assert.Equal(0, l.A.Unacked);
            Assert.False(l.A.Failed);
        }

        [Fact]
        public void UnreliablePassesThroughAndDuplicatesAreDropped()
        {
            var l = new Link();
            var now = DateTime.UtcNow;
            l.A.Send(new byte[] { 7 }, false, now);
            l.A.Send(new byte[] { 9 }, true, now);
            var dup = l.InFlight.Last().f;
            l.Pump();
            l.B.Receive(dup); // duplicate of a delivered fragment
            Assert.Equal(2, l.AtB.Count);
            Assert.Throws<ArgumentException>(() => l.A.Send(new byte[1300], false, now));
        }
    }
}
