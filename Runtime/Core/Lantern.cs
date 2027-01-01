using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild
{
    /// <summary>
    /// Lantern analytics: an offline queue with batching, gzip, retry with
    /// backoff, size limits matching the server, consent, and automatic
    /// session and install events.
    /// </summary>
    public sealed class Lantern
    {
        // Limits from contracts/testvectors/limits.json.
        public const int MaxEventBytes = 8 * 1024;
        public const int MaxProperties = 50;
        public const int MaxPropertyBytes = 1024;
        public const int BatchSize = 100;
        public const int QueueCap = 5000;
        public const int QueueMaxBytes = 2 * 1024 * 1024;
        static readonly Regex NameRe = new Regex("^[a-z][a-z0-9_]{0,63}$");
        static readonly HashSet<string> Core = new HashSet<string> { "install", "session_start", "session_end", "purchase", "crash", "error", "experiment_exposure" };
        const string QueueKey = "guild.lantern.queue";
        const string InstalledKey = "guild.lantern.installed";
        const string ConsentKey = "guild.lantern.consent";

        readonly GuildClient c;
        readonly object mu = new object();
        readonly List<string> queue = new List<string>();
        readonly SemaphoreSlim flushing = new SemaphoreSlim(1, 1);
        int failures;
        int queueBytes;
        bool dirty;
        DateTime lastPersist = DateTime.MinValue;
        DateTime nextAttempt = DateTime.MinValue;
        DateTime sessionStart;
        readonly Random jitter = new Random();

        public string SessionId { get; private set; }
        public int Pending { get { lock (mu) return queue.Count; } }
        public bool Consent { get; private set; }

        internal Lantern(GuildClient c)
        {
            this.c = c;
            var saved = c.Store.Get(ConsentKey);
            Consent = saved != null ? saved == "1" : !c.Options.RequireConsent;
            var q = c.Store.Get(QueueKey);
            if (q != null)
            {
                try { foreach (var e in (List<object>)Json.Parse(q)) { queue.Add((string)e); queueBytes += ((string)e).Length; } }
                catch (Exception) { c.Store.Delete(QueueKey); }
            }
        }

        /// <summary>Turns analytics on or off (persisted). Off drops queued events.</summary>
        public void SetConsent(bool granted)
        {
            Consent = granted;
            c.Store.Set(ConsentKey, granted ? "1" : "0");
            if (!granted) lock (mu) { queue.Clear(); queueBytes = 0; dirty = true; SaveLocked(); }
        }

        /// <summary>Queues an event. Returns false when it's refused (limits, consent).</summary>
        public bool Track(string name, object properties = null)
        {
            if (!Consent) return false;
            if (!NameRe.IsMatch(name ?? "")) { c.Log($"Lantern: '{name}' isn't a valid event name (a–z, 0–9, _; up to 64)."); return false; }
            var props = ToProps(properties);
            if (props == null) return false;
            var ev = new Dictionary<string, object>
            {
                ["event_id"] = Uuid.V7(c.Clock.UtcNow), ["name"] = name, ["ts"] = c.Clock.UtcNow,
                ["session_id"] = SessionId ?? "", ["app_version"] = c.Options.AppVersion, ["build"] = c.Options.Build,
                ["platform"] = c.Options.Platform, ["sdk"] = c.Options.Sdk,
            };
            if (props.Count > 0) ev["properties"] = props;
            if (properties is ExposureInfo x) { ev["experiment_id"] = x.ExperimentId; ev["variant"] = x.Variant; ev.Remove("properties"); }
            var json = Json.Serialize(ev);
            if (Encoding.UTF8.GetByteCount(json) > MaxEventBytes) { c.Log($"Lantern: '{name}' is over 8 KB and was dropped."); return false; }
            lock (mu)
            {
                queue.Add(json);
                queueBytes += json.Length;
                Trim();
                dirty = true;
                // Written at most every 2 s; adapters call SaveQueue() on pause and quit.
                if ((c.Clock.UtcNow - lastPersist).TotalSeconds >= 2) SaveLocked();
            }
            return true;
        }

        Dictionary<string, object> ToProps(object properties)
        {
            var d = new Dictionary<string, object>();
            if (properties == null || properties is ExposureInfo) return d;
            var parsed = properties as IDictionary<string, object> ?? Json.Parse(Json.Serialize(properties)) as Dictionary<string, object>;
            if (parsed == null) return d;
            if (parsed.Count > MaxProperties) { c.Log("Lantern: events can have up to 50 properties."); return null; }
            foreach (var kv in parsed)
            {
                if (!NameRe.IsMatch(kv.Key)) { c.Log($"Lantern: property '{kv.Key}' isn't a valid name."); return null; }
                var size = kv.Value is string s ? Encoding.UTF8.GetByteCount(s) : Encoding.UTF8.GetByteCount(Json.Serialize(kv.Value));
                if (size > MaxPropertyBytes) { c.Log($"Lantern: property '{kv.Key}' is over 1 KB."); return null; }
                d[kv.Key] = kv.Value;
            }
            return d;
        }

        // Keeps the queue under 5,000 events and 2 MB: oldest custom events go first, core events last.
        void Trim()
        {
            var from = 0;
            while (queue.Count > QueueCap || queueBytes > QueueMaxBytes)
            {
                var idx = -1;
                for (var i = from; i < queue.Count; i++) if (!IsCore(queue[i])) { idx = i; break; }
                if (idx < 0) idx = 0;
                else from = idx;
                queueBytes -= queue[idx].Length;
                queue.RemoveAt(idx);
            }
        }

        static bool IsCore(string json)
        {
            foreach (var n in Core) if (json.Contains("\"name\":\"" + n + "\"")) return true;
            return false;
        }

        void SaveLocked()
        {
            if (!dirty) return;
            c.Store.Set(QueueKey, Json.Serialize(queue));
            lastPersist = c.Clock.UtcNow;
            dirty = false;
        }

        /// <summary>Writes the queue to storage now (adapters call this on pause and quit).</summary>
        public void SaveQueue() { lock (mu) SaveLocked(); }

        /// <summary>Sends queued events in batches of 100. Failures back off from 1 s to 5 minutes.</summary>
        public async Task FlushAsync(CancellationToken ct = default)
        {
            if (!c.Squire.Auth.IsSignedIn || c.Clock.UtcNow < nextAttempt) return;
            if (!await flushing.WaitAsync(0, ct)) return;
            try
            {
                while (true)
                {
                    List<string> batch;
                    lock (mu) batch = queue.GetRange(0, Math.Min(BatchSize, queue.Count));
                    if (batch.Count == 0) return;
                    var body = Gzip("{\"events\":[" + string.Join(",", batch) + "]}");
                    try
                    {
                        await c.SendAsync("POST", "/lantern/v1/events", null, true, ct, new Dictionary<string, string> { ["Content-Encoding"] = "gzip" }, body);
                    }
                    catch (GuildException e) when (e.Status >= 400 && e.Status < 500 && e.Status != 401 && e.Status != 408 && e.Status != 429)
                    {
                        c.Log($"Lantern: batch refused ({e.Code}); dropped.");
                    }
                    catch (Exception e)
                    {
                        failures++;
                        var delay = Math.Min(300, Math.Pow(2, failures - 1)) * (0.8 + jitter.NextDouble() * 0.4);
                        nextAttempt = c.Clock.UtcNow.AddSeconds(delay);
                        c.Log($"Lantern: send failed ({e.Message}); retrying in {delay:0} s.");
                        return;
                    }
                    failures = 0;
                    lock (mu)
                    {
                        var n = Math.Min(batch.Count, queue.Count);
                        for (var i = 0; i < n; i++) queueBytes -= queue[i].Length;
                        queue.RemoveRange(0, n);
                        dirty = true;
                        SaveLocked();
                    }
                }
            }
            finally { flushing.Release(); }
        }

        static byte[] Gzip(string s)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Fastest, true))
                {
                    var b = Encoding.UTF8.GetBytes(s);
                    gz.Write(b, 0, b.Length);
                }
                return ms.ToArray();
            }
        }

        /// <summary>Starts a session (and sends install on the first run). Adapters call this on launch and resume.</summary>
        public void StartSession()
        {
            if (c.Store.Get(InstalledKey) == null && Track("install")) c.Store.Set(InstalledKey, "1");
            SessionId = Guid.NewGuid().ToString("N");
            sessionStart = c.Clock.UtcNow;
            Track("session_start");
        }

        /// <summary>Ends the session with its duration. Adapters call this on pause and quit.</summary>
        public void EndSession()
        {
            if (SessionId == null) return;
            Track("session_end", new Dictionary<string, object> { ["duration_seconds"] = Math.Round((c.Clock.UtcNow - sessionStart).TotalSeconds) });
            SessionId = null;
            SaveQueue();
        }

        /// <summary>Reports an exception or error (≤ 1 MB, no identifiers).</summary>
        public async Task ReportCrashAsync(string exceptionType, string message, IList<(string function, string file, int line)> frames, bool fatal = true, CancellationToken ct = default)
        {
            if (!Consent || !c.Squire.Auth.IsSignedIn) return;
            var fs = new List<object>();
            if (frames != null) foreach (var f in frames) fs.Add(new Dictionary<string, object> { ["function"] = f.function, ["file"] = f.file, ["line"] = f.line });
            var body = new Dictionary<string, object>
            {
                ["report_id"] = Uuid.V7(c.Clock.UtcNow), ["ts"] = c.Clock.UtcNow, ["kind"] = fatal ? "crash" : "error",
                ["exception_type"] = exceptionType ?? "Exception", ["message"] = message ?? "", ["frames"] = fs,
                ["session_id"] = SessionId ?? "", ["app_version"] = c.Options.AppVersion, ["build"] = c.Options.Build, ["platform"] = c.Options.Platform,
            };
            try { await c.SendAsync("POST", "/lantern/v1/crashes", body, true, ct); }
            catch (Exception e) { c.Log("Lantern: crash report not sent: " + e.Message); }
        }
    }

    internal sealed class ExposureInfo
    {
        public string ExperimentId;
        public string Variant;
    }

    internal static class Uuid
    {
        static readonly Random R = new Random();

        /// <summary>UUIDv7: time-ordered, so event IDs sort by creation.</summary>
        public static string V7(DateTime now)
        {
            var b = new byte[16];
            lock (R) R.NextBytes(b);
            var ms = (long)(now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            for (var i = 0; i < 6; i++) b[i] = (byte)(ms >> (40 - 8 * i));
            b[6] = (byte)((b[6] & 0x0F) | 0x70);
            b[8] = (byte)((b[8] & 0x3F) | 0x80);
            var h = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            return $"{h.Substring(0, 8)}-{h.Substring(8, 4)}-{h.Substring(12, 4)}-{h.Substring(16, 4)}-{h.Substring(20)}";
        }
    }
}
