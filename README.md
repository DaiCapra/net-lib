# net-lib

[![Tests](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml/badge.svg?branch=master)](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml)

Host-authoritative multiplayer for games in C#.

## Overview

One player is the **host** and runs the authoritative simulation. Every other player is a **client** that holds a replica of the host's world.

- Clients never modify the world directly. They send **commands** ("build a wall here"), and the host decides what to do with them.
- A joining player receives the complete world once, as a **snapshot**.
- From then on the host sends incremental **updates**, about 20 times per second.
- A client whose replica has diverged from the host rejoins and receives a fresh snapshot.

The library handles transport and session management: connections, the lobby, passwords, admins, and the delivery of snapshots, updates and commands. Payloads are opaque byte arrays, so serialization and meaning are up to your game.

## Install

```
git submodule add https://github.com/DaiCapra/net-lib lib/net-lib
```

Then reference the projects you need from `lib/net-lib/src`:

| Project | Purpose |
|---|---|
| `Artmann.Net` | Sessions: joining and leaving, lobby, passwords, admins, commands and replies. |
| `Artmann.Net.LiteNet` | UDP transport. |
| `Artmann.Net.Steam` | Steam transport. |
| `Artmann.Net.Replication` | Change detection: tracks your world state and generates the updates. |
| `Artmann.Net.Server` | Headless dedicated server with a console, bans and admins. |

## Example: a shared counter

The world is a single counter, and any player can ask the host to add to it.

The library only carries byte arrays, so the game needs a way to turn its own types into bytes and back. This example defines the world and the command as ordinary types and serializes them as JSON, which keeps the code readable. A real game would likely pick a compact binary format such as MessagePack; the library does not care which.

```csharp
using System.Text.Json;

public class World
{
    public int Counter { get; set; }
}

public record AddCommand(int Amount);

public static class Bytes
{
    public static byte[] From<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value);
    public static T To<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes)!;
}
```

```
client                              host
  Send(command)      ───────►   OnCommand      executes the command
  OnSnapshot         ◄───────   WriteSnapshot  once, when the player joins
  OnUpdate           ◄───────   WriteUpdate    every send round
```

### Host

The host implements `INetHostGame`, which hands the world to the session and handles incoming commands.

```csharp
using Artmann.Net;

public class HostGame : INetHostGame
{
    public World world = new();
    public HostSession session;

    // Clients whose fingerprint differs are refused, which keeps out incompatible builds.
    public string Version => "1.0";
    public byte[] Fingerprint() => new byte[] { 1 };

    // The complete world, for a player who just joined.
    public byte[] WriteSnapshot(int playerId) => Bytes.From(world);

    // What changed since this player's last update, or null if nothing did.
    // The world here is small enough to send in full every time.
    public byte[]? WriteUpdate(int playerId) => Bytes.From(world);

    // Every command must be answered with a reply that carries the same request number.
    public void OnCommand(int playerId, uint request, byte[] command)
    {
        var add = Bytes.To<AddCommand>(command);
        world.Counter += add.Amount;
        session.Reply(playerId, request, Array.Empty<byte>());
    }

    public void OnMessage(int playerId, byte[] message) { }
}
```

Create a session and start listening:

```csharp
using Artmann.Net;
using Artmann.Net.LiteNet;

var game = new HostGame();
var host = new HostSession(game);
game.session = host;

var listener = new LiteNetListener("my-game");
listener.Start(7777);
host.Listen(listener, new NetHostSettings { hostName = "Ann" });
```

Then drive the session from your game loop:

```csharp
host.Receive(deltaSeconds);   // process incoming commands
// ... simulate ...
host.Update(deltaSeconds);    // send updates when a round is due
```

### Client

The client implements `INetClientGame`, which applies whatever the host sends.

```csharp
using Artmann.Net;

public class ClientGame : INetClientGame
{
    public World world = new();

    // Must match the host's fingerprint.
    public byte[] Fingerprint() => new byte[] { 1 };

    public bool OnSnapshot(byte[] snapshot)
    {
        world = Bytes.To<World>(snapshot);
        return true;
    }

    // Returning false marks the replica as out of sync and ends the session; the client can then rejoin.
    public bool OnUpdate(byte[] update)
    {
        world = Bytes.To<World>(update);
        return true;
    }

    public void OnReply(uint request, byte[] reply) { }
    public void OnMessage(byte[] message) { }
}
```

Connect to the host:

```csharp
using Artmann.Net;
using Artmann.Net.LiteNet;

var game = new ClientGame();
var client = new ClientSession(game);

var link = new LiteNetConnector("my-game");   // the key must match the listener's
link.Connect("127.0.0.1", 7777);

var hello = new HelloMessage { protocol = NetProtocol.Version, name = "Bo" };
client.Connect(link, hello, password: "");
```

Then drive the session from your game loop:

```csharp
client.Update(deltaSeconds);

// The snapshot has been downloaded. Loading it is a separate step so that you choose when it
// happens, for example behind a loading screen. Updates are held back until then.
if (client.State == NetClientState.Ready)
{
    client.LoadWorld();
}
```

Once `LoadWorld` succeeds, the state is `NetClientState.Joined` and the client can send commands:

```csharp
// Ask the host to add 5. The request number is yours to choose and comes back in OnReply.
client.Send(request: 1, Bytes.From(new AddCommand(5)));
```

After the next update, `world.Counter` is 5 on the host and on every client.

## Example: automatic change detection

Sending the whole world on every update does not scale, and tracking changes by hand is error-prone. `Replicator` does the tracking: you register the parts of your world once, and it works out what each player is missing.

**1. Register your state.** The host and the clients must register the same sections under the same names.

```csharp
using System.Buffers;
using System.Text;
using Artmann.Net.Replication;

public class World
{
    public Dictionary<ulong, string> items = new();
    public string weather = "sun";

    public Replicator replicator = new();

    public World()
    {
        // A keyed collection: only entries that were added, changed or removed are sent.
        replicator.AddMap("items", () => items, WriteText, ReadText);

        // A single value: sent in full whenever it changes.
        replicator.AddValue("weather", into => WriteText(weather, into), bytes => weather = ReadText(bytes));
    }

    // Serialization for one entry.
    private static void WriteText(string text, IBufferWriter<byte> into) => Encoding.UTF8.GetBytes(text, into);
    private static string ReadText(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
```

**2. Register the player when they join.** `Join` returns the version that the snapshot corresponds to. Include it in the snapshot so the client knows where its updates start.

```csharp
var host = new World();
var client = new World();
var playerId = 1;

ulong version = host.replicator.Join(playerId);   // host, while writing the snapshot
client.replicator.Start(version);                 // client, after loading the snapshot
```

**3. Mutate the world as usual.** There are no dirty flags to set; the replicator finds the changes when it scans.

```csharp
host.items[1] = "sword";
host.weather = "rain";
```

**4. Write the updates on the host.**

```csharp
host.replicator.Scan();                            // detect changes, once for all players
byte[] update = host.replicator.Write(playerId);   // per player; null if they are up to date
```

**5. Apply them on the client.**

```csharp
client.replicator.Apply(update);

// client.items[1] is now "sword" and client.weather is "rain".
```

To combine this with the sessions from the first example, forward the two update callbacks to the replicator and call `Scan` once per frame before `host.Update`:

```csharp
// INetHostGame
public byte[]? WriteUpdate(int playerId) => world.replicator.Write(playerId);

// INetClientGame
public bool OnUpdate(byte[] update) => world.replicator.Apply(update);
```

For larger worlds, `Replicator` also supports tables whose rows are sent part by part (`AddCompared`), custom table implementations (`ITable`), a cap on rows per update, and one-off events such as a sound or a notification (`AddChannel`).

## Steam and dedicated servers

- **Steam:** swap in `SteamListener` and `SteamConnector` for the LiteNet ones. A host can accept both transports at once through `CompositeListener`.
- **Dedicated server:** implement `IServerGame` and run it with `ServerProgram`. This provides a console with built-in commands (`status`, `players`, `kick`, `ban`, `promote`, `stop`) alongside your own, a ban list, admins, a save on shutdown, and a command line for controlling a running server.
