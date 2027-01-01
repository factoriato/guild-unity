using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Factoriato.Guild
{
    /// <summary>HTTP through UnityWebRequest (works on every Unity platform, including WebGL).</summary>
    public sealed class UnityWebRequestTransport : IHttpTransport
    {
        public Task<HttpResult> SendAsync(HttpRequest request, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<HttpResult>();
            GuildRunner.RunOnMainThread(() =>
            {
                var req = new UnityWebRequest(request.Url, request.Method) { downloadHandler = new DownloadHandlerBuffer(), timeout = 30 };
                if (request.Body != null) req.uploadHandler = new UploadHandlerRaw(request.Body);
                foreach (var h in request.Headers) req.SetRequestHeader(h.Key, h.Value);
                var op = req.SendWebRequest();
                ct.Register(() => GuildRunner.RunOnMainThread(req.Abort));
                op.completed += _ =>
                {
                    try
                    {
                        if (req.result == UnityWebRequest.Result.ConnectionError || req.result == UnityWebRequest.Result.DataProcessingError)
                        {
                            tcs.TrySetException(new System.Net.Http.HttpRequestException(req.error));
                            return;
                        }
                        var res = new HttpResult { Status = (int)req.responseCode, Body = req.downloadHandler.data ?? Array.Empty<byte>() };
                        var headers = req.GetResponseHeaders();
                        if (headers != null) foreach (var kv in headers) res.Headers[kv.Key] = kv.Value;
                        tcs.TrySetResult(res);
                    }
                    finally { req.Dispose(); }
                };
            });
            return tcs.Task;
        }
    }

    /// <summary>Tokens, config cache and the event queue in PlayerPrefs.</summary>
    public sealed class PlayerPrefsPersistence : IPersistence
    {
        readonly string prefix;
        public PlayerPrefsPersistence(string environment) { prefix = "guild." + environment + "."; }
        public string Get(string key) => PlayerPrefs.HasKey(prefix + key) ? PlayerPrefs.GetString(prefix + key) : null;
        public void Set(string key, string value) { PlayerPrefs.SetString(prefix + key, value); }
        public void Delete(string key) { PlayerPrefs.DeleteKey(prefix + key); }
    }

    /// <summary>
    /// Keeps Guild running across scenes: main-thread dispatch, event
    /// flushing every 10 s, session start/end on resume/pause, and crash capture.
    /// </summary>
    [AddComponentMenu("")]
    public sealed class GuildRunner : MonoBehaviour
    {
        static GuildRunner instance;
        static readonly Queue<Action> mainThread = new Queue<Action>();
        static int mainThreadId;
        float nextFlush;
        internal static readonly List<RelayConnection> Relays = new List<RelayConnection>();

        internal static void Ensure()
        {
            if (instance != null) return;
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
            var go = new GameObject("Guild");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideInHierarchy;
            instance = go.AddComponent<GuildRunner>();
        }

        public static void RunOnMainThread(Action a)
        {
            if (Thread.CurrentThread.ManagedThreadId == mainThreadId) { a(); return; }
            lock (mainThread) mainThread.Enqueue(a);
        }

        void Update()
        {
            while (true)
            {
                Action a;
                lock (mainThread) { if (mainThread.Count == 0) break; a = mainThread.Dequeue(); }
                a();
            }
            foreach (var r in Relays.ToArray()) r.Poll();
            if (Time.unscaledTime >= nextFlush && Guild.IsReady)
            {
                nextFlush = Time.unscaledTime + 10f;
                _ = Guild.Lantern.FlushAsync();
            }
        }

        void OnApplicationPause(bool paused)
        {
            if (!Guild.IsReady) return;
            if (paused) { Guild.Lantern.EndSession(); _ = Guild.Lantern.FlushAsync(); }
            else Guild.Lantern.StartSession();
        }

        void OnApplicationQuit()
        {
            if (!Guild.IsReady) return;
            Guild.Lantern.EndSession();
            Guild.Lantern.SaveQueue();
        }

        internal static void CaptureExceptions()
        {
            Application.logMessageReceivedThreaded += (condition, stack, type) =>
            {
                if (type != LogType.Exception && type != LogType.Error) return;
                var frames = ParseStack(stack);
                var exType = type == LogType.Exception && condition.Contains(":") ? condition.Substring(0, condition.IndexOf(':')) : "Error";
                var message = type == LogType.Exception && condition.Contains(":") ? condition.Substring(condition.IndexOf(':') + 1).Trim() : condition;
                RunOnMainThread(() => { if (Guild.IsReady) _ = Guild.Lantern.ReportCrashAsync(exType, message, frames, type == LogType.Exception); });
            };
        }

        // "Namespace.Class.Method (args) (at Assets/Path/File.cs:42)"
        static List<(string, string, int)> ParseStack(string stack)
        {
            var list = new List<(string, string, int)>();
            foreach (var raw in (stack ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var fn = line.Split(' ')[0];
                string file = "";
                var line_ = 0;
                var at = line.LastIndexOf("(at ", StringComparison.Ordinal);
                if (at >= 0)
                {
                    var loc = line.Substring(at + 4).TrimEnd(')');
                    var colon = loc.LastIndexOf(':');
                    if (colon > 0) { file = loc.Substring(0, colon); int.TryParse(loc.Substring(colon + 1), out line_); }
                }
                list.Add((fn, file, line_));
                if (list.Count == 64) break;
            }
            return list;
        }
    }
}
