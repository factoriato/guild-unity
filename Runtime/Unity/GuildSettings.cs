using UnityEngine;

namespace Factoriato.Guild
{
    /// <summary>
    /// Guild settings for this project (Guild › Settings creates
    /// Assets/Guild/Resources/GuildSettings.asset). Contains no secrets: the
    /// public key only identifies the game and environment.
    /// </summary>
    [CreateAssetMenu(menuName = "Guild/Settings", fileName = "GuildSettings")]
    public sealed class GuildSettings : ScriptableObject
    {
        [Tooltip("Your Guild server, e.g. https://guild.example.com (no trailing slash).")]
        public string endpoint = "http://localhost:8700";
        [Tooltip("Project ID from the console, e.g. sc-7c2e91.")]
        public string projectId = "";
        [Tooltip("development or production")]
        public string environment = "development";
        [Tooltip("Public key for the Development environment (pk_dev_…).")]
        public string developmentPublicKey = "";
        [Tooltip("Public key for the Production environment (pk_live_…).")]
        public string productionPublicKey = "";
        [Tooltip("Hold analytics until you call Guild.Lantern.SetConsent(true).")]
        public bool requireConsent;
        [Tooltip("Capture unhandled exceptions as Lantern crash reports.")]
        public bool captureExceptions = true;
        [Tooltip("Sign in anonymously and fetch Remote Config on startup.")]
        public bool autoSignIn = true;

        public const string ResourcePath = "GuildSettings";

        public string PublicKey => environment == "production" ? productionPublicKey : developmentPublicKey;
    }
}
