# Guild sample

1. **Guild › Settings**: set the endpoint, project ID and public keys (console › Deployment › API keys).
2. Add `GuildSample` to an empty GameObject and press Play. It signs in, saves and reloads data, reads a Remote Config value and the player's experiment variant, sends events and submits a score.
3. **2-player local co-op:** press *Host a co-op session* in one instance; type the code into a second instance (a build, or the Editor with ParrelSync-style clones) and press *Join by code*. Both exchange messages through the relay.

For Netcode for GameObjects, add **Guild Relay Transport** to your NetworkManager and call `NetworkManager.StartHost()` on the lobby host after `Guild.Squire.Coop.StartAsync()`, `StartClient()` on members.
