// Crossroads assignment, identical to the server (TECH_SPEC §7.2) and
// checked against contracts/testvectors/assignment.json.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Factoriato.Guild
{
    public static class Assignment
    {
        public const int Buckets = 10000;

        public static void Hash(string salt, string playerId, out int allocBucket, out int variantBucket)
        {
            byte[] h;
            using (var sha = SHA256.Create()) h = sha.ComputeHash(Encoding.UTF8.GetBytes(salt + ":" + playerId));
            allocBucket = (int)(BigEndianU64(h, 0) % Buckets);
            variantBucket = (int)(BigEndianU64(h, 8) % Buckets);
        }

        static ulong BigEndianU64(byte[] b, int o)
        {
            ulong v = 0;
            for (var i = 0; i < 8; i++) v = (v << 8) | b[o + i];
            return v;
        }

        /// <summary>Returns the variant ID, or null when outside the allocation.</summary>
        public static string Assign(string salt, string playerId, double allocationPct, IList<KeyValuePair<string, int>> variants)
        {
            Hash(salt, playerId, out var a, out var v);
            if (a >= allocationPct * 100) return null;
            var cum = 0;
            foreach (var x in variants)
            {
                cum += x.Value;
                if (v < cum) return x.Key;
            }
            return null;
        }

        /// <summary>Dotted versions compared numerically; "1.5.0-beta" ≥ "1.4.0" and &lt; "1.5.0".</summary>
        public static int CompareVersions(string a, string b)
        {
            Split(a, out var na, out var pa);
            Split(b, out var nb, out var pb);
            for (var i = 0; i < Math.Max(na.Count, nb.Count); i++)
            {
                var x = i < na.Count ? na[i] : 0;
                var y = i < nb.Count ? nb[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            if (pa == pb) return 0;
            if (pa == "") return 1;
            if (pb == "") return -1;
            return string.CompareOrdinal(pa, pb) < 0 ? -1 : 1;
        }

        static void Split(string v, out List<int> nums, out string pre)
        {
            v = (v ?? "").Trim();
            if (v.StartsWith("v")) v = v.Substring(1);
            pre = "";
            var i = v.IndexOfAny(new[] { '-', '+' });
            if (i >= 0) { pre = v.Substring(i + 1); v = v.Substring(0, i); }
            nums = new List<int>();
            foreach (var p in v.Split('.'))
                nums.Add(int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0);
        }
    }
}
