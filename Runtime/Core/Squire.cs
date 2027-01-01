using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild
{
    /// <summary>Squire: player identity, data, Remote Config, Leaderboards and Co-op Sessions.</summary>
    public sealed class Squire
    {
        public Auth Auth { get; }
        public Profile Profile { get; }
        public Storage Storage { get; }
        public RemoteConfig RemoteConfig { get; }
        public Leaderboards Leaderboards { get; }
        public Coop Coop { get; }

        internal Squire(GuildClient c)
        {
            Auth = new Auth(c);
            Profile = new Profile(c);
            Storage = new Storage(c);
            RemoteConfig = new RemoteConfig(c);
            Leaderboards = new Leaderboards(c);
            Coop = new Coop(c);
        }
    }

    public sealed class PlayerInfo
    {
        public string Id;
        public string DisplayName;
        public DateTime CreatedAt;
        public bool Anonymous;
        public Dictionary<string, object> Data = new Dictionary<string, object>();

        internal static PlayerInfo From(object o)
        {
            var d = o as Dictionary<string, object> ?? new Dictionary<string, object>();
            var p = new PlayerInfo
            {
                Id = d.TryGetValue("id", out var id) ? id as string : null,
                DisplayName = d.TryGetValue("display_name", out var n) ? n as string : "",
                Anonymous = d.TryGetValue("anonymous", out var a) && a is bool b && b,
            };
            if (d.TryGetValue("created_at", out var ca) && ca is string s) DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out p.CreatedAt);
            if (d.TryGetValue("data", out var data) && data is Dictionary<string, object> dd) p.Data = dd;
            return p;
        }
    }

    public sealed class Auth
    {
        const string RefreshKey = "guild.refresh_token";
        const string PlayerKey = "guild.player";
        readonly GuildClient c;
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        string access;
        DateTime accessExpires;

        internal Auth(GuildClient c) { this.c = c; }

        /// <summary>The signed-in player, or null.</summary>
        public PlayerInfo Player { get; private set; }
        public string PlayerId => Player?.Id;
        public bool IsSignedIn => Player != null;
        public event Action<PlayerInfo> SignedIn;

        /// <summary>Resumes the saved session if there is one, otherwise creates an anonymous player.</summary>
        public async Task<PlayerInfo> SignInAnonymouslyAsync(CancellationToken ct = default)
        {
            if (await TryResumeAsync(ct)) return Player;
            return Accept(await c.SendAsync("POST", "/squire/v1/auth/anonymous", ClientInfo(), false, ct));
        }

        /// <summary>Signs in the player bound to this device (created on first use).</summary>
        public async Task<PlayerInfo> SignInWithDeviceAsync(string deviceId, CancellationToken ct = default)
        {
            var body = ClientInfo();
            body["device_id"] = deviceId;
            return Accept(await c.SendAsync("POST", "/squire/v1/auth/device", body, false, ct));
        }

        /// <summary>Links a custom ID (for example a platform account) to the signed-in player.</summary>
        public async Task LinkCustomIdAsync(string customId, CancellationToken ct = default)
        {
            Player = PlayerInfo.From(await c.SendAsync("POST", "/squire/v1/auth/link", new Dictionary<string, object> { ["custom_id"] = customId }, true, ct));
        }

        public async Task SignOutAsync(CancellationToken ct = default)
        {
            var rt = c.Store.Get(RefreshKey);
            if (rt != null)
            {
                try { await c.SendAsync("POST", "/squire/v1/auth/signout", new Dictionary<string, object> { ["refresh_token"] = rt }, false, ct); }
                catch (GuildException) { }
            }
            c.Store.Delete(RefreshKey);
            c.Store.Delete(PlayerKey);
            access = null;
            Player = null;
        }

        Dictionary<string, object> ClientInfo() => new Dictionary<string, object> { ["platform"] = c.Options.Platform, ["app_version"] = c.Options.AppVersion };

        async Task<bool> TryResumeAsync(CancellationToken ct)
        {
            if (Player != null) return true;
            if (c.Store.Get(RefreshKey) == null) return false;
            try
            {
                await RefreshAsync(ct);
                return Player != null;
            }
            catch (GuildException e) when (e.Status == 401 || e.Status == 403)
            {
                c.Store.Delete(RefreshKey);
                return false;
            }
        }

        PlayerInfo Accept(object res)
        {
            var d = (Dictionary<string, object>)res;
            access = (string)d["access_token"];
            accessExpires = c.Clock.UtcNow.AddSeconds(Convert.ToDouble(d["expires_in"], CultureInfo.InvariantCulture));
            c.Store.Set(RefreshKey, (string)d["refresh_token"]);
            Player = PlayerInfo.From(d["player"]);
            c.Store.Set(PlayerKey, Json.Serialize(d["player"]));
            SignedIn?.Invoke(Player);
            return Player;
        }

        internal async Task RefreshAsync(CancellationToken ct)
        {
            var rt = c.Store.Get(RefreshKey) ?? throw new GuildException(401, "unauthorized", "Sign the player in first.");
            Accept(await c.SendAsync("POST", "/squire/v1/auth/refresh", new Dictionary<string, object> { ["refresh_token"] = rt }, false, ct));
        }

        /// <summary>A valid access token, refreshed 60 s before expiry.</summary>
        internal async Task<string> AccessTokenAsync(CancellationToken ct)
        {
            if (access != null && c.Clock.UtcNow < accessExpires.AddSeconds(-60)) return access;
            await gate.WaitAsync(ct);
            try
            {
                if (access == null || c.Clock.UtcNow >= accessExpires.AddSeconds(-60)) await RefreshAsync(ct);
                return access;
            }
            finally { gate.Release(); }
        }
    }

    public sealed class Profile
    {
        readonly GuildClient c;
        internal Profile(GuildClient c) { this.c = c; }

        public async Task<PlayerInfo> GetAsync(CancellationToken ct = default) => PlayerInfo.From(await c.SendAsync("GET", "/squire/v1/players/me", null, true, ct));

        /// <summary>Updates the display name, avatar and/or profile data (counts toward the 1 MB per player).</summary>
        public async Task<PlayerInfo> SetAsync(string displayName = null, string avatar = null, object data = null, CancellationToken ct = default)
        {
            var body = new Dictionary<string, object>();
            if (displayName != null) body["display_name"] = displayName;
            if (avatar != null) body["avatar"] = avatar;
            if (data != null) body["data"] = data;
            return PlayerInfo.From(await c.SendAsync("PATCH", "/squire/v1/players/me", body, true, ct));
        }
    }

    public sealed class StoredValue
    {
        public string Key;
        public object Value;
        public long Version;
    }

    public sealed class Storage
    {
        public const int MaxValueBytes = 256 * 1024;
        public const int MaxPlayerBytes = 1024 * 1024;
        static readonly Regex KeyRe = new Regex("^[a-z0-9_.-]{1,128}$");
        readonly GuildClient c;
        internal Storage(GuildClient c) { this.c = c; }

        /// <summary>Saves a value (≤ 256 KB). Pass expectedVersion for optimistic writes.</summary>
        public async Task<StoredValue> SaveAsync(string key, object value, long? expectedVersion = null, CancellationToken ct = default)
        {
            if (!KeyRe.IsMatch(key)) throw new GuildException(400, "invalid_key", "Keys use a–z, 0–9, _ . - (up to 128 characters).");
            var body = Encoding.UTF8.GetBytes(Json.Serialize(new Dictionary<string, object> { ["value"] = value }));
            if (body.Length - 10 > MaxValueBytes) throw new GuildException(413, "value_too_large", "A key can hold up to 256 KB.");
            var headers = expectedVersion.HasValue ? new Dictionary<string, string> { ["If-Match"] = expectedVersion.Value.ToString(CultureInfo.InvariantCulture) } : null;
            return ToValue(await c.SendAsync("PUT", "/squire/v1/players/me/storage/" + key, null, true, ct, headers, body));
        }

        /// <summary>Loads a value, or null when the key doesn't exist.</summary>
        public async Task<StoredValue> LoadAsync(string key, CancellationToken ct = default)
        {
            try { return ToValue(await c.SendAsync("GET", "/squire/v1/players/me/storage/" + key, null, true, ct)); }
            catch (GuildException e) when (e.Status == 404) { return null; }
        }

        public async Task<T> LoadAsync<T>(string key, T fallback = default, CancellationToken ct = default)
        {
            var v = await LoadAsync(key, ct);
            return v == null ? fallback : Json.Convert(v.Value, fallback);
        }

        public async Task DeleteAsync(string key, CancellationToken ct = default)
        {
            try { await c.SendAsync("DELETE", "/squire/v1/players/me/storage/" + key, null, true, ct); }
            catch (GuildException e) when (e.Status == 404) { }
        }

        /// <summary>Reads shared global data (read-only to game clients).</summary>
        public async Task<object> LoadGlobalAsync(string key, CancellationToken ct = default)
        {
            try { return ToValue(await c.SendAsync("GET", "/squire/v1/global/" + key, null, false, ct))?.Value; }
            catch (GuildException e) when (e.Status == 404) { return null; }
        }

        static StoredValue ToValue(object o)
        {
            if (!(o is Dictionary<string, object> d)) return null;
            return new StoredValue { Key = d["key"] as string, Value = d["value"], Version = Convert.ToInt64(d["version"], CultureInfo.InvariantCulture) };
        }
    }

    public sealed class RemoteConfig
    {
        const string CacheKey = "guild.config";
        readonly GuildClient c;
        Dictionary<string, object> values = new Dictionary<string, object>();
        string etag;

        internal RemoteConfig(GuildClient c)
        {
            this.c = c;
            var cached = c.Store.Get(CacheKey);
            if (cached != null)
            {
                try { Apply(Json.Parse(cached) as Dictionary<string, object>); }
                catch (FormatException) { c.Store.Delete(CacheKey); }
            }
        }

        public int Version { get; private set; }
        internal List<object> Experiments { get; private set; } = new List<object>();
        public event Action Updated;

        /// <summary>The cached value for key, or fallback. Never blocks.</summary>
        public T Get<T>(string key, T fallback) => values.TryGetValue(key, out var v) ? Json.Convert(v, fallback) : fallback;

        public bool Has(string key) => values.ContainsKey(key);

        internal object Raw(string key) => values.TryGetValue(key, out var v) ? v : null;

        /// <summary>Fetches the live config (If-None-Match; 304 keeps the cache).</summary>
        public async Task RefreshAsync(CancellationToken ct = default)
        {
            var headers = etag != null ? new Dictionary<string, string> { ["If-None-Match"] = etag } : null;
            string newTag = null;
            var res = await c.SendAsync("GET", "/squire/v1/config", null, false, ct, headers, null, r => r.Headers.TryGetValue("ETag", out newTag));
            if (res is Dictionary<string, object> d)
            {
                Apply(d);
                etag = newTag;
                c.Store.Set(CacheKey, Json.Serialize(d));
                Updated?.Invoke();
            }
        }

        void Apply(Dictionary<string, object> d)
        {
            if (d == null) return;
            values = d.TryGetValue("values", out var v) && v is Dictionary<string, object> vd ? vd : new Dictionary<string, object>();
            Version = d.TryGetValue("version", out var ver) ? Convert.ToInt32(ver, CultureInfo.InvariantCulture) : 0;
            Experiments = d.TryGetValue("experiments", out var e) && e is List<object> el ? el : new List<object>();
        }
    }

    public sealed class ScoreEntry
    {
        public long Rank;
        public string PlayerId;
        public string DisplayName;
        public long Score;
    }

    public sealed class Leaderboards
    {
        readonly GuildClient c;
        internal Leaderboards(GuildClient c) { this.c = c; }

        /// <summary>Submits a score; returns the score now on the board and the player's rank.</summary>
        public async Task<(long score, long rank, bool improved)> SubmitAsync(string board, long score, object metadata = null, CancellationToken ct = default)
        {
            var body = new Dictionary<string, object> { ["score"] = score };
            if (metadata != null) body["metadata"] = metadata;
            var d = (Dictionary<string, object>)await c.SendAsync("POST", $"/squire/v1/leaderboards/{board}/scores", body, true, ct);
            return (Convert.ToInt64(d["score"]), Convert.ToInt64(d["rank"]), (bool)d["improved"]);
        }

        public async Task<List<ScoreEntry>> GetTopAsync(string board, int limit = 10, CancellationToken ct = default) =>
            Entries(await c.SendAsync("GET", $"/squire/v1/leaderboards/{board}/top?limit={limit}", null, true, ct));

        public async Task<List<ScoreEntry>> GetAroundAsync(string board, int radius = 5, CancellationToken ct = default) =>
            Entries(await c.SendAsync("GET", $"/squire/v1/leaderboards/{board}/around?radius={radius}", null, true, ct));

        static List<ScoreEntry> Entries(object o)
        {
            var list = new List<ScoreEntry>();
            if (o is Dictionary<string, object> d && d["entries"] is List<object> es)
                foreach (Dictionary<string, object> e in es)
                    list.Add(new ScoreEntry { Rank = Convert.ToInt64(e["rank"]), PlayerId = (string)e["player_id"], DisplayName = (string)e["display_name"], Score = Convert.ToInt64(e["score"]) });
            return list;
        }
    }
}
