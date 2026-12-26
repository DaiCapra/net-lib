namespace Artmann.Net.Replication.Tests
{
    // A tiny game, declared the same way on the host and its clients.
    public class SmallGame
    {
        public readonly TestLog log = new();
        public readonly Replicator replicator;

        public readonly StampedTable units;
        public Dictionary<ulong, string> items = new();
        public readonly MapTable<string> itemTable;
        public readonly PartRows things = new();
        public readonly ComparedTable thingTable;
        public string weather = "sun";
        public readonly Channel<string> chat;

        // Everything a client was told, in order.
        public readonly List<string> calls = new();

        public SmallGame(int unitsPerUpdate = 0, int itemSweep = 1, int thingsPerUpdate = 0)
        {
            replicator = new Replicator(log);
            units = new StampedTable("units", () => replicator.NextVersion);
            replicator.Add(units, unitsPerUpdate);
            itemTable = replicator.AddMap("items", () => items, Codec.Write, Codec.Read, sweep: itemSweep);
            itemTable.Added = (id, item) => calls.Add($"added {id} {item}");
            itemTable.Changed = (id, old, item) => calls.Add($"changed {id} {old} {item}");
            itemTable.Removed = (id, item) => calls.Add($"removed {id} {item}");
            itemTable.Applied = () => calls.Add("applied");
            replicator.AddValue("weather", into => Codec.Write(weather, into), ReadWeather);
            thingTable = replicator.AddCompared("things", things, rowsPerUpdate: thingsPerUpdate);
            chat = replicator.AddChannel<string>("chat", Codec.Write, Codec.Read);
            chat.Received = message => calls.Add($"chat {message}");
        }

        private void ReadWeather(ReadOnlySpan<byte> bytes)
        {
            weather = Codec.Read(bytes);
            calls.Add($"weather {weather}");
        }

        // Joins with a snapshot of this game: a copy of its state.
        public void Join(int id, SmallGame client)
        {
            foreach (var (row, text) in units.rows)
            {
                client.units.rows[row] = text;
            }

            client.items = new Dictionary<ulong, string>(items);
            foreach (var (row, parts) in things.rows)
            {
                client.things.rows[row] = new(parts);
            }

            client.weather = weather;
            client.replicator.Start(replicator.Join(id));
        }

        // Scans once and brings each client up to date.
        public void Round(params SmallGame[] clients)
        {
            replicator.Scan();
            for (var i = 0; i < clients.Length; i++)
            {
                Send(i, clients[i]);
            }
        }

        public byte[] Send(int id, SmallGame client)
        {
            var update = replicator.Write(id);
            if (update != null)
            {
                Assert.That(client.replicator.Apply(update), Is.True, string.Join("\n", client.log.errors));
            }

            return update;
        }

        public string Dump()
        {
            var unitText = string.Join(", ", units.rows.Select(row => $"{row.Key}={row.Value}"));
            var itemText = string.Join(", ", items.OrderBy(row => row.Key).Select(row => $"{row.Key}={row.Value}"));
            return $"{unitText} | {itemText} | {things.Dump()} | {weather}";
        }
    }
}
