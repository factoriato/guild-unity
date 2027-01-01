using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Factoriato.Guild
{
    /// <summary>
    /// The Guild SDK for Unity. Settings come from Assets/Guild/Resources/GuildSettings.asset
    /// (Guild › Settings). Typical use:
    /// <code>
    /// await Guild.Squire.Auth.SignInAnonymouslyAsync();
    /// await Guild.Squire.Storage.SaveAsync("save.slot1", new { level = 3 });
    /// int chaos = Guild.Squire.RemoteConfig.Get("cabin_chaos_level", 3);
    /// Guild.Lantern.Track("level_complete", new { level = 3 });
    /// </code>
    /// </summary>
    public static class Guild
    {
        static GuildClient client;

        public static GuildClient Client => client ?? throw new InvalidOperationException("Guild isn't initialized. Create Guild › Settings, or call Guild.Initialize().");
        public static bool IsReady => client != null;
        public static Squire Squire => Client.Squire;
        public static Lantern Lantern => Client.Lantern;
        public static Crossroads Crossroads => Client.Crossroads;

        /// <summary>Raised when startup sign-in and config refresh finish (or fail).</summary>
        public static event Action<Exception> Started;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoStart()
        {
            var settings = Resources.Load<GuildSettings>(GuildSettings.ResourcePath);
            if (settings == null || string.IsNullOrEmpty(settings.PublicKey)) return;
            Initialize(settings);
            if (settings.autoSignIn) _ = StartAsync();
        }

        /// <summary>Creates the client from settings (called automatically when GuildSettings exists).</summary>
        public static GuildClient Initialize(GuildSettings settings)
        {
            GuildRunner.Ensure();
            var options = new GuildOptions
            {
                Endpoint = settings.endpoint, ProjectId = settings.projectId, PublicKey = settings.PublicKey, Environment = settings.environment,
                AppVersion = Application.version, Build = Application.buildGUID, Platform = Application.platform.ToString(), RequireConsent = settings.requireConsent,
            };
            client = new GuildClient(options, new UnityWebRequestTransport(), new PlayerPrefsPersistence(settings.environment), new SystemClock(), m => Debug.Log("[Guild] " + m));
            if (settings.captureExceptions) GuildRunner.CaptureExceptions();
            return client;
        }

        static async Task StartAsync()
        {
            Exception error = null;
            try
            {
                await Squire.Auth.SignInAnonymouslyAsync();
                Lantern.StartSession();
                await Squire.RemoteConfig.RefreshAsync();
            }
            catch (Exception e)
            {
                error = e;
                Debug.LogWarning("[Guild] Startup: " + e.Message + " (the cached config is used until the server is reachable)");
            }
            Started?.Invoke(error);
        }

        /// <summary>Connects to the current lobby's relay; packets are dispatched on the main thread.</summary>
        public static RelayConnection ConnectRelay()
        {
            var conn = Squire.Coop.Connect();
            GuildRunner.Relays.Add(conn);
            return conn;
        }

        public static void DisconnectRelay(RelayConnection conn)
        {
            GuildRunner.Relays.Remove(conn);
            conn.Dispose();
        }
    }
}
