using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild
{
    /// <summary>
    /// The Guild client for one game environment: Squire, Lantern and
    /// Crossroads share one player identity. Engine adapters create it with a
    /// transport and persistence; games use the static Guild facade.
    /// </summary>
    public sealed class GuildClient
    {
        public const string Version = "0.1.0";

        public GuildOptions Options { get; }
        public Squire Squire { get; }
        public Lantern Lantern { get; }
        public Crossroads Crossroads { get; }

        internal readonly IHttpTransport Http;
        internal readonly IPersistence Store;
        internal readonly IClock Clock;
        internal Action<string> Log = _ => { };

        public GuildClient(GuildOptions options, IHttpTransport http, IPersistence store, IClock clock = null, Action<string> log = null)
        {
            Options = options ?? throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrEmpty(options.PublicKey)) throw new ArgumentException("GuildOptions.PublicKey is required (Deployment › API keys in the console).");
            Http = http;
            Store = store;
            Clock = clock ?? new SystemClock();
            if (log != null) Log = log;
            Squire = new Squire(this);
            Lantern = new Lantern(this);
            Crossroads = new Crossroads(this);
        }

        internal string Url(string path) => Options.Endpoint.TrimEnd('/') + path;

        /// <summary>Sends a JSON request. auth: "key" (public key), "player" (key + access token).</summary>
        internal async Task<object> SendAsync(string method, string path, object body, bool player, CancellationToken ct, Dictionary<string, string> headers = null, byte[] rawBody = null, Action<HttpResult> onResponse = null)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var req = new HttpRequest { Method = method, Url = Url(path) };
                req.Headers["X-Guild-Key"] = Options.PublicKey;
                req.Headers["Accept"] = "application/json";
                if (headers != null) foreach (var kv in headers) req.Headers[kv.Key] = kv.Value;
                if (player)
                {
                    var token = await Squire.Auth.AccessTokenAsync(ct);
                    req.Headers["Authorization"] = "Bearer " + token;
                }
                if (rawBody != null) req.Body = rawBody;
                else if (body != null) req.Body = Encoding.UTF8.GetBytes(Json.Serialize(body));
                if (req.Body != null) req.Headers["Content-Type"] = "application/json";

                var res = await Http.SendAsync(req, ct);
                onResponse?.Invoke(res);
                var text = res.Body.Length > 0 ? Encoding.UTF8.GetString(res.Body) : "";
                if (res.Status >= 200 && res.Status < 300) return text.Length > 0 ? Json.Parse(text) : null;
                if (res.Status == 304) return null;
                string code = "http_" + res.Status, message = "Guild answered " + res.Status;
                try
                {
                    if (Json.Parse(text) is Dictionary<string, object> env && env.TryGetValue("error", out var e) && e is Dictionary<string, object> err)
                    {
                        code = err.TryGetValue("code", out var c) ? c as string : code;
                        message = err.TryGetValue("message", out var m) ? m as string : message;
                    }
                }
                catch (FormatException) { }
                if (player && attempt == 0 && res.Status == 401 && code == "token_expired")
                {
                    await Squire.Auth.RefreshAsync(ct);
                    continue;
                }
                throw new GuildException(res.Status, code, message);
            }
            throw new GuildException(401, "unauthorized", "Sign the player in first.");
        }
    }
}
