using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild.Tests
{
    public sealed class FakeClock : IClock
    {
        public DateTime UtcNow { get; set; } = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>Routes requests to handlers by "METHOD path" and records them.</summary>
    public sealed class FakeHttp : IHttpTransport
    {
        public readonly List<HttpRequest> Requests = new List<HttpRequest>();
        public readonly Dictionary<string, Func<HttpRequest, HttpResult>> Routes = new Dictionary<string, Func<HttpRequest, HttpResult>>();
        public bool Offline;

        public Task<HttpResult> SendAsync(HttpRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (Offline) throw new System.Net.Http.HttpRequestException("offline");
            var path = new Uri(request.Url).PathAndQuery.Split('?')[0];
            var key = request.Method + " " + path;
            foreach (var r in Routes)
                if (key == r.Key || (r.Key.EndsWith("*") && key.StartsWith(r.Key.TrimEnd('*'))))
                    return Task.FromResult(r.Value(request));
            return Task.FromResult(Json(404, new { error = new { code = "not_found", message = "Not found." } }));
        }

        public static HttpResult Json(int status, object body) => new HttpResult { Status = status, Body = Encoding.UTF8.GetBytes(Factoriato.Guild.Json.Serialize(body)) };

        public static object Tokens(string player, int expiresIn = 900) => new Dictionary<string, object>
        {
            ["player_id"] = player, ["access_token"] = "at-" + Guid.NewGuid(), ["expires_in"] = expiresIn, ["refresh_token"] = "rt-" + Guid.NewGuid(), ["created"] = true,
            ["player"] = new Dictionary<string, object> { ["id"] = player, ["display_name"] = "", ["anonymous"] = true, ["created_at"] = "2027-01-01T11:00:00Z", ["data"] = new Dictionary<string, object>() },
        };
    }
}
