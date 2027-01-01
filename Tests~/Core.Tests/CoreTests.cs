using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Factoriato.Guild.Tests
{
    public class JsonTests
    {
        [Fact]
        public void RoundTrips()
        {
            var v = Json.Parse("{\"a\":[1,2.5,\"x\\n\",true,null],\"b\":{\"c\":-3}}") as Dictionary<string, object>;
            Assert.Equal(1L, ((List<object>)v["a"])[0]);
            Assert.Equal(2.5, ((List<object>)v["a"])[1]);
            Assert.Equal("x\n", ((List<object>)v["a"])[2]);
            Assert.Equal(-3L, ((Dictionary<string, object>)v["b"])["c"]);
            Assert.Equal("{\"level\":3,\"name\":\"Ana\"}", Json.Serialize(new { level = 3, name = "Ana" }));
            Assert.Equal(5, Json.Convert(5L, 0));
            Assert.Equal(1.15f, Json.Convert(1.15, 0f));
            Assert.Throws<FormatException>(() => Json.Parse("{\"a\":"));
        }
    }

    public class AssignmentTests
    {
        [Fact]
        public void MatchesSharedVectors()
        {
            var doc = (Dictionary<string, object>)Json.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testvectors", "assignment.json")));
            var vectors = (List<object>)doc["vectors"];
            Assert.True(vectors.Count >= 30);
            foreach (Dictionary<string, object> v in vectors)
            {
                Assignment.Hash((string)v["salt"], (string)v["player_id"], out var a, out var b);
                Assert.Equal(Convert.ToInt32(v["alloc_bucket"]), a);
                Assert.Equal(Convert.ToInt32(v["variant_bucket"]), b);
                var variants = ((List<object>)v["variants"]).Cast<Dictionary<string, object>>().Select(x => new KeyValuePair<string, int>((string)x["id"], Convert.ToInt32(x["weight"]))).ToList();
                var got = Assignment.Assign((string)v["salt"], (string)v["player_id"], Convert.ToDouble(v["allocation_pct"]), variants) ?? "";
                Assert.Equal((string)v["expected"], got);
            }
        }

        [Theory]
        [InlineData("1.4.0", "1.4.0", 0)]
        [InlineData("1.10.0", "1.9.9", 1)]
        [InlineData("1.5.0-beta", "1.5.0", -1)]
        [InlineData("1.5.0-beta", "1.4.0", 1)]
        public void ComparesVersions(string a, string b, int want) => Assert.Equal(want, Assignment.CompareVersions(a, b));
    }

    public class ClientTests
    {
        static (GuildClient c, FakeHttp http, FakeClock clock, MemoryPersistence store) Make(Action<FakeHttp> routes = null)
        {
            var http = new FakeHttp();
            http.Routes["POST /squire/v1/auth/anonymous"] = _ => FakeHttp.Json(200, FakeHttp.Tokens("p_8f3a21c4"));
            http.Routes["POST /squire/v1/auth/refresh"] = _ => FakeHttp.Json(200, FakeHttp.Tokens("p_8f3a21c4"));
            routes?.Invoke(http);
            var clock = new FakeClock();
            var store = new MemoryPersistence();
            var c = new GuildClient(new GuildOptions { PublicKey = "pk_dev_test", AppVersion = "1.4.1", Platform = "windows" }, http, store, clock);
            return (c, http, clock, store);
        }

        [Fact]
        public async Task SignsInAndRefreshesBeforeExpiry()
        {
            var (c, http, clock, store) = Make(h => h.Routes["GET /squire/v1/players/me"] = r => FakeHttp.Json(200, ((Dictionary<string, object>)FakeHttp.Tokens("p_8f3a21c4"))["player"]));
            var p = await c.Squire.Auth.SignInAnonymouslyAsync();
            Assert.Equal("p_8f3a21c4", p.Id);
            Assert.NotNull(store.Get("guild.refresh_token"));
            await c.Squire.Profile.GetAsync();
            Assert.DoesNotContain(http.Requests, r => r.Url.EndsWith("/refresh"));
            clock.UtcNow = clock.UtcNow.AddMinutes(14.5); // within 60 s of expiry
            await c.Squire.Profile.GetAsync();
            Assert.Contains(http.Requests, r => r.Url.EndsWith("/auth/refresh"));
            Assert.All(http.Requests, r => Assert.Equal("pk_dev_test", r.Headers["X-Guild-Key"]));

            // A new client resumes the saved session instead of creating a player.
            var c2 = new GuildClient(c.Options, http, store, clock);
            var before = http.Requests.Count(r => r.Url.EndsWith("/auth/anonymous"));
            await c2.Squire.Auth.SignInAnonymouslyAsync();
            Assert.Equal(before, http.Requests.Count(r => r.Url.EndsWith("/auth/anonymous")));
        }

        [Fact]
        public async Task ServerErrorsCarryTheirCode()
        {
            var (c, _, _, _) = Make(h => h.Routes["PUT /squire/v1/players/me/storage/*"] = _ => FakeHttp.Json(413, new { error = new { code = "player_quota_exceeded", message = "1 MB" } }));
            await c.Squire.Auth.SignInAnonymouslyAsync();
            var e = await Assert.ThrowsAsync<GuildException>(() => c.Squire.Storage.SaveAsync("save", new { level = 3 }));
            Assert.Equal("player_quota_exceeded", e.Code);
            await Assert.ThrowsAsync<GuildException>(() => c.Squire.Storage.SaveAsync("Bad Key", 1));
            var big = new string('a', 256 * 1024 + 1);
            Assert.Equal("value_too_large", (await Assert.ThrowsAsync<GuildException>(() => c.Squire.Storage.SaveAsync("big", big))).Code);
        }

        [Fact]
        public async Task RemoteConfigCachesAndFallsBack()
        {
            var calls = 0;
            var (c, http, clock, store) = Make(h => h.Routes["GET /squire/v1/config"] = r =>
            {
                calls++;
                if (r.Headers.TryGetValue("If-None-Match", out var tag) && tag == "\"v3-e0\"") return new HttpResult { Status = 304 };
                var res = FakeHttp.Json(200, new { version = 3, values = new { cabin_chaos_level = 5, enemy_spawn_rate = 1.15 }, experiments = new object[0] });
                res.Headers["ETag"] = "\"v3-e0\"";
                return res;
            });
            Assert.Equal(3, c.Squire.RemoteConfig.Get("cabin_chaos_level", 3));
            await c.Squire.RemoteConfig.RefreshAsync();
            Assert.Equal(5, c.Squire.RemoteConfig.Get("cabin_chaos_level", 3));
            await c.Squire.RemoteConfig.RefreshAsync();
            Assert.Equal(2, calls);
            Assert.Equal(1.15f, c.Squire.RemoteConfig.Get("enemy_spawn_rate", 1f), 3);
            // Offline start: the cached config is used.
            http.Offline = true;
            var c2 = new GuildClient(c.Options, http, store, clock);
            Assert.Equal(5, c2.Squire.RemoteConfig.Get("cabin_chaos_level", 3));
        }

        [Fact]
        public void TrackChecksLimitsBeforeQueueing()
        {
            var (c, _, _, _) = Make();
            Assert.True(c.Lantern.Track("level_complete", new { level = 3 }));
            Assert.False(c.Lantern.Track("Bad-Name"));
            var many = Enumerable.Range(0, 51).ToDictionary(i => "p" + i, i => (object)i);
            Assert.False(c.Lantern.Track("x", many));
            Assert.False(c.Lantern.Track("x", new Dictionary<string, object> { ["note"] = new string('a', 1025) }));
            Assert.True(c.Lantern.Track("x", new Dictionary<string, object> { ["note"] = new string('a', 1024) }));
            var tooBig = Enumerable.Range(0, 9).ToDictionary(i => "p" + i, i => (object)new string('y', 1000));
            Assert.False(c.Lantern.Track("big", tooBig));
            Assert.Equal(2, c.Lantern.Pending);
        }

        [Fact]
        public void QueueCapKeepsCoreEventsAndSurvivesRestart()
        {
            var (c, http, clock, store) = Make();
            c.Lantern.StartSession(); // install + session_start
            for (var i = 0; i < Lantern.QueueCap + 50; i++) c.Lantern.Track("spam");
            Assert.Equal(Lantern.QueueCap, c.Lantern.Pending);
            c.Lantern.SaveQueue();
            var c2 = new GuildClient(c.Options, http, store, clock);
            Assert.Equal(Lantern.QueueCap, c2.Lantern.Pending);
            var q = ((List<object>)Json.Parse(store.Get("guild.lantern.queue"))).Cast<string>().ToList();
            Assert.Contains(q, e => e.Contains("\"name\":\"install\""));
            Assert.Contains(q, e => e.Contains("\"name\":\"session_start\""));
        }

        [Fact]
        public async Task FlushBatchesGzipAndBacksOff()
        {
            var batches = new List<int>();
            var fail = true;
            var (c, http, clock, _) = Make(h => h.Routes["POST /lantern/v1/events"] = r =>
            {
                if (fail) return FakeHttp.Json(503, new { error = new { code = "unavailable", message = "down" } });
                Assert.Equal("gzip", r.Headers["Content-Encoding"]);
                using var gz = new GZipStream(new MemoryStream(r.Body), CompressionMode.Decompress);
                using var rd = new StreamReader(gz);
                var doc = (Dictionary<string, object>)Json.Parse(rd.ReadToEnd());
                batches.Add(((List<object>)doc["events"]).Count);
                return FakeHttp.Json(200, new { accepted = 1 });
            });
            await c.Squire.Auth.SignInAnonymouslyAsync();
            for (var i = 0; i < 250; i++) c.Lantern.Track("level_complete");
            await c.Lantern.FlushAsync();
            Assert.Equal(250, c.Lantern.Pending);
            fail = false;
            await c.Lantern.FlushAsync(); // still backing off: no request
            Assert.Empty(batches);
            clock.UtcNow = clock.UtcNow.AddSeconds(3);
            await c.Lantern.FlushAsync();
            Assert.Equal(new[] { 100, 100, 50 }, batches);
            Assert.Equal(0, c.Lantern.Pending);
        }

        [Fact]
        public void ConsentOffDropsEvents()
        {
            var http = new FakeHttp();
            var c = new GuildClient(new GuildOptions { PublicKey = "pk", RequireConsent = true }, http, new MemoryPersistence(), new FakeClock());
            Assert.False(c.Lantern.Track("level_complete"));
            c.Lantern.SetConsent(true);
            Assert.True(c.Lantern.Track("level_complete"));
            c.Lantern.SetConsent(false);
            Assert.Equal(0, c.Lantern.Pending);
        }

        [Fact]
        public async Task CrossroadsAssignsLocallyAndExposesOncePerSession()
        {
            var exp = new Dictionary<string, object>
            {
                ["id"] = "exp_1", ["key"] = "cabin_chaos_v2", ["kind"] = "experiment", ["config_key"] = "cabin_chaos_level", ["salt"] = "cabin_chaos_v2_s1",
                ["allocation_pct"] = 100, ["audience"] = new Dictionary<string, object> { ["min_version"] = "1.4.0" },
                ["variants"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "control", ["weight"] = 5000, ["value"] = 3, ["control"] = true },
                    new Dictionary<string, object> { ["id"] = "b", ["weight"] = 5000, ["value"] = 5 },
                },
            };
            var (c, _, _, _) = Make(h => h.Routes["GET /squire/v1/config"] = _ => FakeHttp.Json(200, new Dictionary<string, object> { ["version"] = 1, ["values"] = new Dictionary<string, object> { ["cabin_chaos_level"] = 3 }, ["experiments"] = new List<object> { exp } }));
            await c.Squire.Auth.SignInAnonymouslyAsync();
            await c.Squire.RemoteConfig.RefreshAsync();
            c.Lantern.StartSession();
            var variant = c.Crossroads.GetVariant("cabin_chaos_v2");
            var expected = Assignment.Assign("cabin_chaos_v2_s1", "p_8f3a21c4", 100, new[] { new KeyValuePair<string, int>("control", 5000), new KeyValuePair<string, int>("b", 5000) });
            Assert.Equal(expected, variant);
            Assert.Equal(variant == "b" ? 5 : 3, c.Crossroads.GetConfig("cabin_chaos_level", 0));
            c.Crossroads.GetConfig("cabin_chaos_level", 0);
            var pending = c.Lantern.Pending; // install, session_start, one exposure
            Assert.Equal(3, pending);
            c.Lantern.EndSession();
            c.Lantern.StartSession();
            c.Crossroads.GetVariant("cabin_chaos_v2");
            Assert.Equal(pending + 3, c.Lantern.Pending); // session_end, session_start, exposure again
            // Outside the audience: no variant, no exposure.
            var old = new GuildClient(new GuildOptions { PublicKey = "pk", AppVersion = "1.3.0" }, new FakeHttp(), new MemoryPersistence(), new FakeClock());
            Assert.Null(old.Crossroads.GetVariant("cabin_chaos_v2"));
        }
    }
}
