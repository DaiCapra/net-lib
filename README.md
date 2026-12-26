# net-lib

[![Tests](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml/badge.svg?branch=master)](https://github.com/DaiCapra/net-lib/actions/workflows/tests.yml)

Multiplayer for games, where one player hosts.

## What it is

One player is the **host**. The host's game is the real one. Every other player is a **client** and sees a copy of it.

- A client never changes the world itself. It sends a **command** ("build a wall here") and the host decides.
- A player who joins gets the whole world once. This is the **snapshot**.
- After that the host sends only what changed, about 20 times a second. These are the **updates**.
- If a client's copy goes wrong, it joins again and gets a new snapshot.

The library moves the bytes and looks after the players. Your game decides what the bytes mean.

## Install

```
git submodule add https://github.com/DaiCapra/net-lib lib/net-lib
```

Then reference the projects you use in `lib/net-lib/src`:

| Project | What it does |
|---|---|
| `Artmann.Net` | Sessions: players join and leave, lobby, passwords, admins, commands and replies. |
| `Artmann.Net.LiteNet` | The link over UDP. |
| `Artmann.Net.Steam` | The link over Steam. |
| `Artmann.Net.Replication` | Finds what changed in your world and writes the updates for you. |
| `Artmann.Net.Server` | A server without a window: console, bans, admins. |

## Example: a tiny game

The whole world is one number. A command adds to it.

The game tells the library four things: its world, what changed, what to do with a command, and how to load what the host sent.

```csharp
using Artmann.Net;

public class CounterGame : INetHostGame, INetClientGame
{
    public int value;
    public HostSession? host;

    // The number each player has now.
    private readonly Dictionary<int, int> _sent = new();

    public string Version => "1.0";

    // The same bytes on both sides, or the host says no to the player.
    public byte[] Fingerprint() => new byte[] { 1 };

    // Host: the whole world, for a player who joins.
    public byte[] WriteSnapshot(int playerId)
    {
        _sent[playerId] = value;
        return BitConverter.GetBytes(value);
    }

    // Host: what changed for this player. Null when nothing did.
    public byte[]? WriteUpdate(int playerId)
    {
        if (_sent[playerId] == value)
        {
            return null;
        }

        _sent[playerId] = value;
        return BitConverter.GetBytes(value);
    }

    // Host: a player asks for something. Always answer.
    public void OnCommand(int playerId, uint request, byte[] command)
    {
        value += command[0];
        host!.Reply(playerId, request, Array.Empty<byte>());
    }

    // Client: the world from the host.
    public bool OnSnapshot(byte[] snapshot)
    {
        value = BitConverter.ToInt32(snapshot);
        return true;
    }

    // Client: a change from the host. Return false if it can't be used: the client then joins again.
    public bool OnUpdate(byte[] update)
    {
        value = BitConverter.ToInt32(update);
        return true;
    }

    public void OnReply(uint request, byte[] reply) { }
    public void OnMessage(int playerId, byte[] message) { }
    public void OnMessage(byte[] message) { }
}
```

The host opens a port and calls two methods every frame:

```csharp
using Artmann.Net;
using Artmann.Net.LiteNet;

var game = new CounterGame();
var host = new HostSession(game);
game.host = host;

var listener = new LiteNetListener("my-game");   // both sides use the same key
listener.Start(7777);
host.Listen(listener, new NetHostSettings { hostName = "Ann" });

// Every frame:
host.Receive(deltaSeconds);   // reads what the players sent
// ... run your game ...
host.Update(deltaSeconds);    // sends the updates
```

A client connects and calls one method every frame:

```csharp
var game = new CounterGame();
var client = new ClientSession(game);

var link = new LiteNetConnector("my-game");
link.Connect("127.0.0.1", 7777);
client.Connect(link, new HelloMessage { protocol = NetProtocol.Version, name = "Bo" }, password: "");

// Every frame:
client.Update(deltaSeconds);
if (client.State == NetClientState.Ready)
{
    client.LoadWorld();   // the snapshot is here: load it. Updates follow.
}

// Once joined (client.State == NetClientState.Joined), ask the host to add 5:
client.Send(request: 1, new byte[] { 5 });
```

After a moment `game.value` is 5 on both sides.

## Example: let the library find the changes

In a real game you don't want to work out "what changed" by hand. `Replicator` does it. You tell it what your world is made of, the same way on the host and on the client.

```csharp
using System.Buffers;
using System.Text;
using Artmann.Net.Replication;

public class World
{
    public Dictionary<ulong, string> items = new();
    public string weather = "sun";

    public readonly Replicator replicator = new();

    public World()
    {
        // Many things with an id: only the ones that changed are sent.
        replicator.AddMap("items", () => items, Write, Read);

        // One small thing: sent whole when it changed.
        replicator.AddValue("weather", into => Write(weather, into), bytes => weather = Read(bytes));
    }

    private static void Write(string text, IBufferWriter<byte> into) => Encoding.UTF8.GetBytes(text, into);

    private static string Read(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
```

```csharp
var host = new World();
var client = new World();

// A player joins. Send your world as the snapshot, and this number with it.
ulong version = host.replicator.Join(playerId);

// The client loaded the snapshot. It starts from the same number.
client.replicator.Start(version);

// The host's world changes.
host.items[1] = "sword";
host.weather = "rain";

// Host, every send round: look for changes once, then write each player's update.
host.replicator.Scan();
byte[] update = host.replicator.Write(playerId);   // null when nothing changed

// Client:
client.replicator.Apply(update);   // client.items[1] is "sword", client.weather is "rain"
```

To use both together, `WriteUpdate` returns `replicator.Write(playerId)` and `OnUpdate` returns `replicator.Apply(update)`.

There is more for bigger worlds: tables whose rows are sent part by part (`AddCompared`), your own tables (`ITable`), a limit on rows per update, and one-off messages such as a sound or a notice (`AddChannel`).

## Steam and a dedicated server

- **Steam:** use `SteamListener` and `SteamConnector` in place of the UDP ones. A host can listen on both at once with `CompositeListener`.
- **Dedicated server:** implement `IServerGame` and start it with `ServerProgram`. You get a console with commands (`status`, `players`, `kick`, `ban`, `promote`, `stop`, and your own), a ban list, admins, a save when it stops, and a command line that talks to a running server.
