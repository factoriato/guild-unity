using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factoriato.Guild
{
    /// <summary>
    /// Crossroads: variants assigned locally from the experiments delivered
    /// with Remote Config, with the same function as the server, and one
    /// exposure event per experiment per session.
    /// </summary>
    public sealed class Crossroads
    {
        readonly GuildClient c;
        readonly HashSet<string> exposed = new HashSet<string>();
        string exposedSession;

        internal Crossroads(GuildClient c) { this.c = c; }

        /// <summary>The player's variant of an experiment (by key), or null when not in it.</summary>
        public string GetVariant(string experimentKey)
        {
            var e = Find(x => (string)x["key"] == experimentKey);
            return e == null ? null : Resolve(e, out _);
        }

        /// <summary>The value of a Remote Config key, taking running experiments into account.</summary>
        public T GetConfig<T>(string configKey, T fallback)
        {
            var e = Find(x => (string)x["config_key"] == configKey);
            if (e != null)
            {
                var variant = Resolve(e, out var value);
                if (variant != null && value != null) return Json.Convert(value, fallback);
            }
            return c.Squire.RemoteConfig.Get(configKey, fallback);
        }

        Dictionary<string, object> Find(Func<Dictionary<string, object>, bool> match)
        {
            foreach (var o in c.Squire.RemoteConfig.Experiments)
                if (o is Dictionary<string, object> d && match(d)) return d;
            return null;
        }

        // Assigns the player, sends the exposure once per session, and returns
        // the variant ID (value = its config value, null for control).
        string Resolve(Dictionary<string, object> e, out object value)
        {
            value = null;
            var player = c.Squire.Auth.Player;
            if (player == null || !InAudience(e, player)) return null;
            var variants = new List<KeyValuePair<string, int>>();
            var values = new Dictionary<string, object>();
            var controls = new HashSet<string>();
            foreach (Dictionary<string, object> v in (List<object>)e["variants"])
            {
                var id = (string)v["id"];
                variants.Add(new KeyValuePair<string, int>(id, Convert.ToInt32(v["weight"], CultureInfo.InvariantCulture)));
                values[id] = v.TryGetValue("value", out var val) ? val : null;
                if (v.TryGetValue("control", out var ctl) && ctl is bool b && b) controls.Add(id);
            }
            var alloc = Convert.ToDouble(e["allocation_pct"], CultureInfo.InvariantCulture);
            var assigned = Assignment.Assign((string)e["salt"], player.Id, alloc, variants);
            var kind = e.TryGetValue("kind", out var k) ? k as string : "experiment";
            var reported = assigned ?? (kind == "rollout" ? "control" : null); // rollout holdout (TECH_SPEC §7.3)
            if (reported != null) Expose((string)e["id"], reported);
            if (assigned == null || controls.Contains(assigned)) return assigned;
            value = values[assigned];
            return assigned;
        }

        bool InAudience(Dictionary<string, object> e, PlayerInfo p)
        {
            if (!(e.TryGetValue("audience", out var a) && a is Dictionary<string, object> aud)) return true;
            if (aud.TryGetValue("platforms", out var pl) && pl is List<object> pls && pls.Count > 0)
            {
                var ok = false;
                foreach (var x in pls) ok |= string.Equals((string)x, c.Options.Platform, StringComparison.OrdinalIgnoreCase);
                if (!ok) return false;
            }
            if (aud.TryGetValue("min_version", out var min) && min is string mins && mins != "" && Assignment.CompareVersions(c.Options.AppVersion, mins) < 0) return false;
            if (aud.TryGetValue("max_version", out var max) && max is string maxs && maxs != "" && Assignment.CompareVersions(c.Options.AppVersion, maxs) > 0) return false;
            if (aud.TryGetValue("new_players_days", out var nd) && nd != null && Convert.ToInt32(nd, CultureInfo.InvariantCulture) > 0)
            {
                var days = Convert.ToInt32(nd, CultureInfo.InvariantCulture);
                if (p.CreatedAt == default || (c.Clock.UtcNow - p.CreatedAt).TotalDays > days) return false;
            }
            return true;
        }

        void Expose(string experimentId, string variant)
        {
            var session = c.Lantern.SessionId ?? "";
            if (session != exposedSession) { exposed.Clear(); exposedSession = session; }
            if (!exposed.Add(experimentId)) return;
            c.Lantern.Track("experiment_exposure", new ExposureInfo { ExperimentId = experimentId, Variant = variant });
        }
    }
}
