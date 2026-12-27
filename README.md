# net-lib

[![Tests](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml/badge.svg?branch=master)](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml)

Host-authoritative multiplayer for games in C#.

## Overview

One player is the **host** and runs the authoritative simulation. Every other player is a **client** that holds a replica of the host's world.

- Clients never modify the world directly. They send **commands** ("build a wall here"), and the host decides what to do with them.
- A joining player receives the complete world once, as a **snapshot**.
- From then on the host sends incremental **updates**, about 20 times per second.
- A client whose replica has diverged from the host rejoins and receives a fresh snapshot.

The library handles transport and session management: connections, the lobby, passwords, admins, and the delivery of snapshots, updates and commands. Commands and messages are sent as your own types. The world travels as bytes that your game produces, with the built-in serializer, the change detection in `Artmann.Net.Replication`, or a format of your own.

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

```
client                              host
  Send(command)      ───────►   OnCommand      executes the command
  OnSnapshot         ◄───────   WriteSnapshot  once, when the player joins
  OnUpdate           ◄───────   WriteUpdate    every send round
```

The world and the command are ordinary types:

```csharp
public class World
{
    public int Counter;
}

public record AddCommand(int Amount);
```

Commands are sent as they are. Snapshots and updates are byte arrays that the game produces; this example writes them with `NetCodec.Default`, the built-in serializer. It takes any public type and sends its public fields and properties, with nothing to annotate.

### Host

The host implements `INetHostGame`, which supplies the world: all of it for a player who joins, and what changed for those already in.

```csharp
using Artmann.Net;

public class HostGame : INetHostGame
{
    public World world = new();

    // Clients whose fingerprint differs are refused, which keeps out incompatible builds.
    public string Version => "1.0";
    public byte[] Fingerprint() => new byte[] { 1 };

    // The complete world, for a player who just joined.
    public byte[] WriteSnapshot(int playerId) => NetCodec.Default.Write(world);

    // What changed since this player's last update, or null if nothing did.
    // The world here is small enough to send in full every time.
    public byte[]? WriteUpdate(int playerId) => NetCodec.Default.Write(world);
}
```

Create a session, give it a handler for each command type, and start listening:

```csharp
using Artmann.Net;
using Artmann.Net.LiteNet;

var game = new HostGame();
var host = new HostSession(game);

host.OnCommand<AddCommand>((playerId, add) => game.world.Counter += add.Amount);

var listener = new LiteNetListener("my-game");
listener.Start(7777);
host.Listen(listener, new NetHostSettings { hostName = "Alice" });
```

Then drive the session from your game loop:

```csharp
host.Receive(deltaSeconds);   // run the handlers of incoming commands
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
        world = NetCodec.Default.Read<World>(snapshot);
        return true;
    }

    // Returning false marks the replica as out of sync and ends the session; the client can then rejoin.
    public bool OnUpdate(byte[] update)
    {
        world = NetCodec.Default.Read<World>(update);
        return true;
    }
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
client.Connect(link, name: "Bob");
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
client.Send(new AddCommand(5));
```

After the next update, `world.Counter` is 5 on the host and on every client.

### Replies and messages

A command handler can return a value, which goes back to the client that sent the command:

```csharp
// Host
host.OnCommand<AddCommand, int>((playerId, add) => game.world.Counter += add.Amount);

// Client
client.Send(new AddCommand(5), (int total) => Console.WriteLine($"The counter is now {total}."));
```

Anything that is neither world state nor a command can be sent as a message, in either direction:

```csharp
public record Chat(string Text);

// Host: pass a player's line on to everyone.
host.OnMessage<Chat>((playerId, chat) => host.SendAll(chat));

// Client
client.OnMessage<Chat>(chat => Console.WriteLine(chat.Text));
client.SendMessage(new Chat("hello"));
```

Every type that is sent needs a handler on the receiving side. A command or message without one is treated as a protocol error, and the connection it came over is closed.

### Serialization

`NetCodec` is MessagePack underneath, so a type annotated with `[MessagePackObject]` is written in its compact form. To use another serializer, implement `INetCodec` (two methods) and pass it to both sessions.

The byte-level API remains for games that write their own bytes: `client.Send(request, bytes)` arrives in `INetHostGame.OnCommand`, and the host answers with `host.Reply`.

## Example: automatic change detection

Sending the whole world on every update does not scale, and tracking changes by hand is error-prone. `Replicator` does the tracking: you register the parts of your world once, and it works out what each player is missing.

**1. Register your state.** The host and the clients must register the same sections under the same names.

```csharp
using Artmann.Net;
using Artmann.Net.Replication;

public class World
{
    public Dictionary<ulong, string> items = new();
    public string weather = "sun";

    public Replicator replicator = new(codec: NetCodec.Default);

    public World()
    {
        // A keyed collection: only entries that were added, changed or removed are sent.
        replicator.AddMap("items", () => items);

        // A single value: sent in full whenever it changes.
        replicator.AddValue("weather", () => weather, value => weather = value);
    }
}
```

The codec serializes the entries and values. Each registration also has an overload that takes your own write and read functions, for state that needs a hand-tuned encoding.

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

Then tell the replicator when a player leaves. It keeps every change until all its players have received it, so without this its memory grows for as long as the host runs:

```csharp
host.PlayerLeft += (playerId, _) => game.world.replicator.Leave(playerId);   // host is the HostSession
```

For larger worlds, `Replicator` also supports tables whose rows are sent part by part (`AddCompared`), custom table implementations (`ITable`), a cap on rows per update, and one-off events such as a sound or a notification (`AddChannel`).

## Steam and dedicated servers

- **Steam:** swap in `SteamListener` and `SteamConnector` for the LiteNet ones. A host can accept both transports at once through `CompositeListener`.
- **Dedicated server:** implement `IServerGame` and run it with `ServerProgram`. This provides a console with built-in commands (`status`, `players`, `kick`, `ban`, `promote`, `stop`) alongside your own, a ban list, admins, a save on shutdown, and a command line for controlling a running server.

## Encryption

A dedicated server encrypts every connection, and clients must too. With `ServerProgram` there is nothing to set up: the server's key is made on the first run and kept in `server.key` in the data folder. Keep that file secret, and take it along when you move the server, because players' games refuse a server whose key has changed. A game that builds its own `ServerSetup` sets `key = ServerKeyFile.Load(folder)`.

The client wraps its link and remembers the server's key:

```csharp
var known = new KnownServers(Path.Combine(saveFolder, "servers.json"));
var address = "play.example.com:7777";

var connector = new LiteNetConnector("my-game", extraMessageBytes: SecureTransport.Overhead);
connector.Connect("play.example.com", 7777);
var link = SecureTransport.Client(connector, known.KeyOf(address));   // null the first time: takes any key
client.Connect(link, name: "Bob");
var isKeyHandled = known.KeyOf(address) != null;

// Each frame, after client.Update. In these states the host has accepted the join:
var isAccepted = client.State is NetClientState.Lobby or NetClientState.Downloading
    or NetClientState.Ready or NetClientState.Joined;
if (isAccepted && !isKeyHandled)
{
    isKeyHandled = true;
    try
    {
        known.Remember(address, link.ServerKey);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        // The file can't be written. The game goes on, and the next connect takes any key again.
    }
}

// Once client.State is Disconnected:
if (link.IsServerKeyWrong)
{
    // Not the server from last time. Warn the player; known.Forget(address) accepts the new key.
}
```

The key is remembered only once the host has accepted the join, so a connection that was refused leaves nothing behind. The first connect still trusts whoever accepted it, and an impostor can accept anyone. The server logs a short fingerprint of its key at start, and `SecureKey.FingerprintOf(link.ServerKey)` gives the same digits for a player to compare. A player-hosted game can encrypt its UDP links the same way with `SecureListener`. Steam links are encrypted by Steam.

When a server promotes a player, the player's game makes a key pair. `AdminChanged` gives your game the private key (`NetAdminState.key`): store it per server, keep it secret, and pass it to `LoginAdminKey` on later joins. The server only ever gets the public key. Every login is tied to the encrypted connection it is made on, so a wrapper around an `ITransport` must forward its `ChannelBinding`.
