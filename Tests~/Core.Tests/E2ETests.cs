using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Factoriato.Guild.Tests
{
    /// <summary>HttpClient transport for running the core outside Unity.</summary>
    public sealed class HttpClientTransport : IHttpTransport
    {
        static readonly HttpClient Client = new HttpClient();

        public async Task<HttpResult> SendAsync(HttpRequest request, CancellationToken ct)
        {
            var msg = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
            if (request.Body != null) msg.Content = new ByteArrayContent(request.Body);
            foreach (var h in request.Headers)
            {
                if (h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)) msg.Content?.Headers.TryAddWithoutValidation(h.Key, h.Value);
                else msg.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            var res = await Client.SendAsync(msg, ct);
            var r = new HttpResult { Status = (int)res.StatusCode, Body = await res.Content.ReadAsByteArrayAsync(ct) };
            foreach (var h in res.Headers) r.Headers[h.Key] = string.Join(",", h.Value);
            return r;
        }
    }

    /// <summary>Runs against a real server when GUILD_E2E_ENDPOINT and GUILD_E2E_KEY are set (sdk/e2e/run.sh).</summary>
    [Trait("Category", "E2E")]
    public class E2ETests
    {
        static string Env(string k) => Environment.GetEnvironmentVariable(k) ?? "";

        [Fact]
        public async Task FirstSuccessJourney()
        {
            if (Env("GUILD_E2E_ENDPOINT") == "") return; // not configured: skipped
            var c = new GuildClient(new GuildOptions { Endpoint = Env("GUILD_E2E_ENDPOINT"), PublicKey = Env("GUILD_E2E_KEY"), AppVersion = "1.4.1", Platform = "windows" },
                new HttpClientTransport(), new MemoryPersistence(), null, Console.WriteLine);
            var player = await c.Squire.Auth.SignInAnonymouslyAsync();
            Assert.StartsWith("p_", player.Id);
            c.Lantern.StartSession();
            await c.Squire.Storage.SaveAsync("save.slot1", new { level = 3, engine = "unity" });
            var saved = await c.Squire.Storage.LoadAsync("save.slot1");
            Assert.Equal("unity", ((Dictionary<string, object>)saved.Value)["engine"]);
            await c.Squire.RemoteConfig.RefreshAsync();
            Assert.True(c.Squire.RemoteConfig.Has(Env("GUILD_E2E_CONFIG_KEY")));
            var variant = c.Crossroads.GetVariant(Env("GUILD_E2E_EXPERIMENT"));
            Assert.Contains(variant, new[] { "control", "b" });
            Assert.Equal(variant == "b" ? 5 : 3, c.Crossroads.GetConfig("cabin_chaos_level", 0));
            c.Lantern.Track("level_complete", new { level = 3 });
            await c.Lantern.FlushAsync();
            Assert.Equal(0, c.Lantern.Pending);
            var outPath = Env("GUILD_E2E_OUT");
            if (outPath != "") File.WriteAllText(outPath, Json.Serialize(new Dictionary<string, object> { ["player_id"] = player.Id, ["variant"] = variant }));
        }

        [Fact]
        public async Task TwoPlayersThroughTheRelay()
        {
            // UDP to the relay's published port: Linux hosts and CI (Colima on macOS doesn't forward UDP).
            if (Env("GUILD_E2E_ENDPOINT") == "" || Env("GUILD_E2E_RELAY") != "1") return;
            GuildClient Make() => new GuildClient(new GuildOptions { Endpoint = Env("GUILD_E2E_ENDPOINT"), PublicKey = Env("GUILD_E2E_KEY") }, new HttpClientTransport(), new MemoryPersistence());
            var host = Make();
            var guest = Make();
            await host.Squire.Auth.SignInAnonymouslyAsync();
            await guest.Squire.Auth.SignInAnonymouslyAsync();
            var lobby = await host.Squire.Coop.CreateLobbyAsync(2);
            await guest.Squire.Coop.JoinByCodeAsync(lobby.Code);
            await host.Squire.Coop.StartAsync();
            await guest.Squire.Coop.RefreshAsync();
            using var h = host.Squire.Coop.Connect();
            using var g = guest.Squire.Coop.Connect();
            var got = new List<string>();
            g.DataReceived += (from, data) => got.Add(System.Text.Encoding.UTF8.GetString(data));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && got.Count == 0)
            {
                h.Poll();
                g.Poll();
                if (h.Bound && g.Bound) h.Send(RelayConnection.Broadcast, System.Text.Encoding.UTF8.GetBytes("state:tick"));
                await Task.Delay(50);
            }
            Assert.True(h.IsHost);
            Assert.Contains("state:tick", got);
        }
    }
}
