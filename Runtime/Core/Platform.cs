// Engine-neutral plumbing: options, HTTP and persistence abstractions.
// The Unity adapter supplies UnityWebRequest, PlayerPrefs and main-thread
// dispatch; tests supply fakes.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Factoriato.Guild
{
    /// <summary>Settings for one game environment. No secrets: the public key identifies the game.</summary>
    public sealed class GuildOptions
    {
        public string Endpoint = "http://localhost:8700";
        public string ProjectId = "";
        public string PublicKey = "";
        public string Environment = "development";
        public string AppVersion = "";
        public string Build = "";
        public string Platform = "";
        public string Sdk = "unity/" + GuildClient.Version;
        /// <summary>When true, analytics waits for Lantern.SetConsent(true).</summary>
        public bool RequireConsent;
    }

    public sealed class HttpRequest
    {
        public string Method = "GET";
        public string Url = "";
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public byte[] Body;
    }

    public sealed class HttpResult
    {
        public int Status;
        public byte[] Body = Array.Empty<byte>();
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public interface IHttpTransport
    {
        /// <summary>Sends a request. Network failures throw; HTTP errors return their status.</summary>
        Task<HttpResult> SendAsync(HttpRequest request, CancellationToken ct);
    }

    /// <summary>Small key-value persistence (tokens, config cache, the event queue).</summary>
    public interface IPersistence
    {
        string Get(string key);
        void Set(string key, string value);
        void Delete(string key);
    }

    public interface IClock
    {
        DateTime UtcNow { get; }
    }

    public sealed class SystemClock : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    public sealed class MemoryPersistence : IPersistence
    {
        readonly Dictionary<string, string> d = new Dictionary<string, string>();
        public string Get(string key) { lock (d) return d.TryGetValue(key, out var v) ? v : null; }
        public void Set(string key, string value) { lock (d) d[key] = value; }
        public void Delete(string key) { lock (d) d.Remove(key); }
    }

    /// <summary>An API error with the server's stable code (e.g. value_too_large).</summary>
    public sealed class GuildException : Exception
    {
        public int Status { get; }
        public string Code { get; }
        public GuildException(int status, string code, string message) : base(message) { Status = status; Code = code; }
    }
}
