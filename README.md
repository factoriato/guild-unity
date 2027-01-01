# Guild for Unity

The Unity SDK for [Guild](https://factoriato.com/guild/): **Squire** (players, storage, Remote Config, Leaderboards, Co-op Sessions), **Lantern** (analytics and crash reports) and **Crossroads** (experiments and rollouts). It talks to a Guild server you host yourself.

- Unity 2022.3 LTS or Unity 6.
- Install: Package Manager › *Add package from git URL*: `https://github.com/factoriato/guild-unity.git#0.1.0`
- Package `com.factoriato.guild`, namespace `Factoriato.Guild`. MIT licence.

## Set up

**Guild › Settings** creates `Assets/Guild/Resources/GuildSettings.asset`. Fill in the endpoint, project ID, environment and the public keys from the console (Deployment › API keys). Public keys identify the game; **never put a server key in a build**.

## Use

```csharp
using Factoriato.Guild;

await Guild.Squire.Auth.SignInAnonymouslyAsync();           // or SignInWithDeviceAsync(id)
await Guild.Squire.Storage.SaveAsync("save.slot1", new { level = 3 });
var save = await Guild.Squire.Storage.LoadAsync("save.slot1");
int chaos = Guild.Squire.RemoteConfig.Get("cabin_chaos_level", 3);
await Guild.Squire.Leaderboards.SubmitAsync("distance", 1200);
var lobby = await Guild.Squire.Coop.CreateLobbyAsync(4);     // lobby.Code = "K7QX2M"
Guild.Lantern.Track("level_complete", new { level = 3 });
string variant = Guild.Crossroads.GetVariant("cabin_chaos_v2");
```

With settings present, the SDK signs in anonymously, starts a Lantern session and refreshes Remote Config on startup (`Guild.Started` fires when done). Events are queued offline, batched, gzipped and retried with backoff; unhandled exceptions become crash reports. Full guide: `docs/sdk/README.md` in the Guild server repository, or https://factoriato.com/guild/docs/.

## Tests

The engine-free core (`Runtime/Core`) is tested with .NET: `dotnet test Tests~/Core.Tests`.
