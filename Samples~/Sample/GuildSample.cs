using System;
using System.Text;
using System.Threading.Tasks;
using Factoriato.Guild;
using UnityEngine;

/// <summary>
/// Exercises every Guild call. Add to an empty GameObject, create Guild ›
/// Settings with your server and public key, and press Play. Run two builds
/// (or the Editor and a build) and type the host's join code in the second to
/// test 2-player co-op through the relay.
/// </summary>
public sealed class GuildSample : MonoBehaviour
{
    string log = "";
    string joinCode = "";
    RelayConnection relay;

    void Start() => Guild.Started += async error => { if (error == null) await RunAll(); else Print("Startup failed: " + error.Message); };

    async Task RunAll()
    {
        try
        {
            Print($"Signed in as {Guild.Squire.Auth.PlayerId}");
            await Guild.Squire.Profile.SetAsync(displayName: "Captain " + UnityEngine.Random.Range(1, 99));
            await Guild.Squire.Storage.SaveAsync("save.slot1", new { level = 3, coins = 120 });
            var save = await Guild.Squire.Storage.LoadAsync("save.slot1");
            Print($"Loaded save.slot1 v{save.Version}: {Json.Serialize(save.Value)}");
            Print($"cabin_chaos_level = {Guild.Crossroads.GetConfig("cabin_chaos_level", 3)} (variant: {Guild.Crossroads.GetVariant("cabin_chaos_v2") ?? "not in experiment"})");
            Guild.Lantern.Track("level_complete", new { level = 3, seconds = 42.5 });
            await Guild.Lantern.FlushAsync();
            Print("Sent analytics events");
            try
            {
                var (score, rank, _) = await Guild.Squire.Leaderboards.SubmitAsync("distance", 1200);
                Print($"Leaderboard: score {score}, rank {rank}");
                foreach (var e in await Guild.Squire.Leaderboards.GetTopAsync("distance", 5)) Print($"  #{e.Rank} {e.PlayerId} {e.Score}");
            }
            catch (GuildException e) { Print($"Leaderboards: {e.Code} (create a 'distance' board and switch the module on)"); }
        }
        catch (GuildException e) { Print($"{e.Code}: {e.Message}"); }
    }

    async void Host()
    {
        try
        {
            var lobby = await Guild.Squire.Coop.CreateLobbyAsync(2);
            Print($"Lobby {lobby.Code}: share this code");
            await Guild.Squire.Coop.StartAsync();
            Connect();
        }
        catch (GuildException e) { Print($"Co-op: {e.Code} {e.Message}"); }
    }

    async void Join()
    {
        try
        {
            var lobby = await Guild.Squire.Coop.JoinByCodeAsync(joinCode);
            if (lobby.RelayToken == null) lobby = await Guild.Squire.Coop.RefreshAsync();
            Connect();
        }
        catch (GuildException e) { Print($"Join: {e.Code} {e.Message}"); }
    }

    void Connect()
    {
        relay = Guild.ConnectRelay();
        relay.Connected += () => { Print($"Relay: slot {relay.Slot}, host {relay.HostSlot}"); relay.Send(RelayConnection.Broadcast, Encoding.UTF8.GetBytes("hello from " + relay.Slot)); };
        relay.DataReceived += (from, data) => Print($"From slot {from}: {Encoding.UTF8.GetString(data)}");
        relay.PeerJoined += p => { Print($"Slot {p} joined"); relay.Send(p, Encoding.UTF8.GetBytes("welcome")); };
        relay.HostChanged += h => Print($"Host is now slot {h}");
    }

    void OnGUI()
    {
        GUILayout.BeginArea(new Rect(10, 10, 520, Screen.height - 20));
        GUILayout.Label("Guild sample");
        if (GUILayout.Button("Host a co-op session")) Host();
        GUILayout.BeginHorizontal();
        joinCode = GUILayout.TextField(joinCode, 6, GUILayout.Width(100));
        if (GUILayout.Button("Join by code")) Join();
        GUILayout.EndHorizontal();
        if (relay != null && GUILayout.Button($"Ping relay ({relay.RttMs:0} ms)")) relay.Ping();
        GUILayout.TextArea(log);
        GUILayout.EndArea();
    }

    void Print(string s)
    {
        Debug.Log("[GuildSample] " + s);
        log = s + "\n" + log;
    }
}
