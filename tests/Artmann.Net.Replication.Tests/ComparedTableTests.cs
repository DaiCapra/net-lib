namespace Artmann.Net.Replication.Tests
{
    public class ComparedTableTests
    {
        private const int Sweep = 4;

        [Test]
        public void Only_The_Changed_Part_Is_Sent_And_A_Gone_One_Removed()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.things.Set(1, "c", "0");
            host.Join(0, client);
            host.things.Set(1, "b", "1");
            host.things.rows[1].Remove("a");

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "changed 1 b -a" }));
            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Gone_Part_That_Comes_Back_The_Same_Is_Sent_Again()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.Join(0, client);
            host.things.rows[1].Remove("a");
            host.Round(client);
            host.things.Set(1, "a", "0");

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "changed 1 -a", "changed 1 a" }));
        }

        // The write sends the part while it is back, and no scan sees that.
        [Test]
        public void Gone_Part_Sent_While_It_Was_Back_Is_Told_Again()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.Join(0, client);
            host.things.rows[1].Remove("a");
            host.replicator.Scan();
            host.things.Set(1, "a", "0");
            host.Send(0, client);
            host.things.rows[1].Remove("a");

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "changed 1 a", "changed 1 b -a" }));
            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Gone_Parts_Are_Dropped_When_Every_Reader_Has_Passed_Them()
        {
            var writer = new PartWriter(new NameTable());
            var row = new RowStamp();
            for (var version = 1UL; version <= 10; version++)
            {
                writer.Oldest = version - 1;
                writer.StartCompare(row, version);
                writer.Begin($"part{version}");
                writer.Begin("same");
                writer.EndCompare();
            }

            Assert.That(row.parts.Take(row.count).Select(part => part.name), Is.EquivalentTo(new[] { "part9", "part10", "same" }));
        }

        [Test]
        public void Gone_Part_Reaches_A_Reader_That_Is_Behind()
        {
            var host = new SmallGame();
            var fast = new SmallGame();
            var slow = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.Join(0, fast);
            host.Join(1, slow);
            host.things.rows[1].Remove("a");
            for (var i = 0; i < 3; i++)
            {
                host.Round(fast);
            }

            host.Send(1, slow);
            Assert.That(slow.Dump(), Is.EqualTo(host.Dump()));

            // Now it is dropped, and comes back as a new one.
            host.Round(fast, slow);
            host.things.Set(1, "a", "0");
            host.Round(fast, slow);

            Assert.That(fast.Dump(), Is.EqualTo(host.Dump()));
            Assert.That(slow.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Row_Without_Parts_That_Was_Away_During_The_Write_Is_Sent()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.things.rows[1] = new();
            host.replicator.Scan();
            host.things.rows.Remove(1);
            Assert.That(host.replicator.Write(0), Is.Null);
            host.things.rows[1] = new();

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "added 1" }));
        }

        // Sweep 0: the rows are touched. 2: they are in the slice of the scan that throws.
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void Scan_That_Threw_Is_Done_Over(int sweep)
        {
            var rows = new PartRows();
            var copy = new PartRows();
            foreach (var each in new[] { rows, copy })
            {
                each.Set(2, "a", "0");
                each.Set(4, "a", "0");
                each.Set(4, "bad", "0");
            }

            var host = new Replicator();
            var client = new Replicator();
            var table = host.AddCompared("things", rows, sweep);
            client.AddCompared("things", copy);
            client.Start(host.Join(0));
            rows.rows.Remove(2);
            rows.Set(4, "a", "1");
            rows.failing.Add("bad");
            table.Touch(2);
            table.Touch(4);
            Assert.Throws<InvalidOperationException>(() => host.Scan());
            rows.failing.Clear();

            host.Scan();

            Assert.That(client.Apply(host.Write(0)), Is.True);
            Assert.That(copy.Dump(), Is.EqualTo(rows.Dump()));
        }

        // Row 3 was compared before the scan threw, and changes again before the next one.
        [TestCase(false)]
        [TestCase(true)]
        public void Touch_After_A_Scan_That_Threw_Is_Compared_By_The_Next(bool isThrowingAgain)
        {
            var rows = new PartRows();
            var copy = new PartRows();
            foreach (var each in new[] { rows, copy })
            {
                each.Set(3, "a", "0");
                each.Set(4, "bad", "0");
            }

            var host = new Replicator();
            var client = new Replicator();
            var table = host.AddCompared("things", rows, sweep: 0);
            client.AddCompared("things", copy);
            client.Start(host.Join(0));
            rows.failing.Add("bad");
            for (var i = 1; i <= (isThrowingAgain ? 3 : 1); i++)
            {
                rows.Set(3, "a", i.ToString());
                table.Touch(3);
                table.Touch(4);
                Assert.Throws<InvalidOperationException>(() => host.Scan());
            }

            rows.failing.Clear();
            rows.Set(3, "a", "last");
            table.Touch(3);

            host.Scan();

            Assert.That(table.LastScanRows, Is.EqualTo(2));
            Assert.That(client.Apply(host.Write(0)), Is.True);
            Assert.That(copy.Dump(), Is.EqualTo(rows.Dump()));
            host.Scan();
            Assert.That(table.LastScanRows, Is.Zero);
        }

        // The value is scanned after the table, which had no trouble itself.
        [Test]
        public void Touch_After_A_Later_Section_Threw_Is_Compared_By_The_Next()
        {
            var items = new Dictionary<ulong, string> { [3] = "a" };
            var isFailing = false;
            var host = new Replicator();
            var table = host.AddMap("items", () => items, Codec.Write, Codec.Read, sweep: 0);
            host.AddValue("bad", into =>
            {
                if (isFailing)
                {
                    throw new InvalidOperationException("Failing value.");
                }
            }, null);
            host.Join(0);
            isFailing = true;
            items[3] = "b";
            table.Touch(3);
            Assert.Throws<InvalidOperationException>(() => host.Scan());
            isFailing = false;
            items[3] = "c";
            table.Touch(3);

            host.Scan();

            Assert.That(table.LastScanRows, Is.EqualTo(1));
        }

        [Test]
        public void Row_Whose_Finding_Threw_Is_Found_Again()
        {
            var host = Host(sweep: 0, rows: 3, out var client);
            var isFailing = true;
            host.itemTable.Found = (id, item) =>
            {
                if (isFailing)
                {
                    throw new InvalidOperationException("Failing find.");
                }

                host.itemTable.Touch(3);
            };
            host.items[3] = "beside 20";
            host.items[20] = "new";
            host.itemTable.Touch(20);
            Assert.Throws<InvalidOperationException>(() => host.replicator.Scan());
            isFailing = false;

            host.Round(client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void New_Row_Without_Parts_Is_Sent()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.things.rows[1] = new();

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "added 1" }));
        }

        [Test]
        public void Changes_For_A_Row_The_Client_Lacks_Are_Logged()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.things.Set(1, "a", "0");
            host.Join(0, client);
            client.things.rows.Clear();
            host.things.Set(1, "a", "1");
            host.replicator.Scan();

            Assert.That(client.replicator.Apply(host.replicator.Write(0)), Is.False);
            Assert.That(client.log.errors.Single(), Does.StartWith("Row 1 of 'things'"));
        }

        // The write sends a state no scan saw. When it is undone before the next scan, the row looks
        // unchanged, but the client has the other state.
        [Test]
        public void Change_Sent_Between_Scans_And_Undone_Is_Corrected()
        {
            var host = Host(sweep: 0, rows: 1, out var client);
            host.items[1] = "x";
            host.itemTable.Touch(1);
            host.replicator.Scan();
            host.items[1] = "y";
            host.Send(0, client);
            host.items[1] = "x";

            host.Round(client);

            Assert.That(client.items[1], Is.EqualTo("x"));
        }

        [Test]
        public void Without_A_Sweep_Only_Touched_Rows_Are_Compared()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.items[3] = "x";
            host.items[4] = "y";
            host.itemTable.Touch(3);
            host.itemTable.Touch(3);

            host.Round(client);

            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(1));
            Assert.That(client.items[3], Is.EqualTo("x"));
            Assert.That(client.items[4], Is.EqualTo("0"));
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.Zero);
        }

        [Test]
        public void Touch_Finds_A_New_And_A_Gone_Row()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.items.Remove(3);
            host.items[20] = "new";
            host.itemTable.Touch(3);
            host.itemTable.Touch(20);

            host.Round(client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void New_Row_Is_Found_By_The_Count_Without_A_Touch()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.items[20] = "new";
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(1));
            host.items.Remove(5);

            host.Round(client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Signal_Compares_Every_Row_Once()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.items[3] = "x";
            host.itemTable.Signal();

            host.Round(client);

            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(10));
            Assert.That(client.items[3], Is.EqualTo("x"));
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.Zero);
        }

        [Test]
        public void Join_Compares_Every_Row()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.items[3] = "x";
            host.items.Remove(5);
            host.items[20] = "new";

            host.Join(1, new SmallGame());
            host.Send(0, client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Sweep_Compares_A_Slice_Each_Scan_And_Every_Row_In_Turn()
        {
            var host = Host(Sweep, rows: 40, out var client);
            for (var id = 1UL; id <= 40; id++)
            {
                host.items[id] = "x";
            }

            for (var i = 1; i <= Sweep; i++)
            {
                host.Round(client);
                Assert.That(host.itemTable.LastScanRows, Is.EqualTo(10));
                Assert.That(client.items.Values.Count(item => item == "x"), Is.EqualTo(i * 10));
            }
        }

        [Test]
        public void Sweep_Finds_A_Row_Swapped_For_Another()
        {
            var host = Host(Sweep, rows: 10, out var client);
            host.items.Remove(5);
            host.items[20] = "new";

            for (var i = 0; i < Sweep; i++)
            {
                host.Round(client);
            }

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Found_Row_Can_Touch_Others()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.itemTable.Found = (id, item) => host.itemTable.Touch(3);
            host.items[3] = "beside 20";
            host.items[20] = "new";
            host.itemTable.Touch(20);

            host.Round(client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Signal_During_A_Scan_Is_Kept_For_The_Next()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.itemTable.Found = (id, item) => host.itemTable.Signal();
            host.items[3] = "x";
            host.items[20] = "new";
            host.itemTable.Touch(20);
            host.Round(client);

            host.Round(client);

            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(11));
            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.Zero);
        }

        // The row was compared before the new one changed it.
        [Test]
        public void Touch_Of_A_Row_The_Scan_Has_Passed_Is_Kept_For_The_Next()
        {
            var host = Host(sweep: 0, rows: 10, out var client);
            host.itemTable.Found = (id, item) =>
            {
                host.items[3] = "beside 20";
                host.itemTable.Touch(3);
            };
            host.items[20] = "new";
            host.itemTable.Touch(3);
            host.itemTable.Touch(20);
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(2));

            host.Round(client);

            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(1));
            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
            host.Round(client);
            Assert.That(host.itemTable.LastScanRows, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Change_During_A_Scan_Of_All_Is_Found_By_The_Next(bool isSignal)
        {
            var items = new Dictionary<ulong, string> { [1] = "a", [2] = "b" };
            var copy = new Dictionary<ulong, string>(items);
            var host = new Replicator();
            var client = new Replicator();
            MapTable<string> table = null;
            var isDue = false;
            table = host.AddMap("items", () => items, (item, into) =>
            {
                Codec.Write(item, into);
                if (!isDue || item != "b")
                {
                    return;
                }

                isDue = false;
                items[1] = "x";
                if (isSignal)
                {
                    table.Signal();
                }
                else
                {
                    table.Touch(1);
                }
            }, Codec.Read, sweep: 0);
            client.AddMap("items", () => copy, Codec.Write, Codec.Read);
            client.Start(host.Join(0));
            isDue = true;
            table.Signal();
            host.Scan();
            Assert.That(isDue, Is.False);
            Assert.That(host.Write(0), Is.Null);

            host.Scan();
            client.Apply(host.Write(0));

            Assert.That(copy[1], Is.EqualTo("x"));
            host.Scan();
            Assert.That(table.LastScanRows, Is.Zero);
        }

        [Test]
        public void Item_Added_Under_A_Removed_Id_Is_Told_As_Both()
        {
            var host = Host(sweep: 1, rows: 1, out var client);
            host.items.Remove(1);
            host.replicator.Scan();
            host.items[1] = "new";

            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "removed 1 0", "added 1 new", "applied" }));
            Assert.That(client.items[1], Is.EqualTo("new"));
        }

        [Test]
        public void Item_Added_Under_A_Removed_Id_Is_Kept_When_The_Callback_Throws()
        {
            var host = Host(sweep: 1, rows: 1, out var client);
            client.itemTable.Removed = (id, item) => throw new InvalidOperationException("Failing callback.");
            host.items.Remove(1);
            host.replicator.Scan();
            host.items[1] = "new";
            host.replicator.Scan();

            Assert.That(client.replicator.Apply(host.replicator.Write(0)), Is.False);

            Assert.That(client.log.errors.Single(), Does.Contain("Failing callback."));
            Assert.That(client.items[1], Is.EqualTo("new"));
        }

        [Test]
        public void Table_Says_When_A_Touch_Is_Wasted()
        {
            var host = new SmallGame(itemSweep: 0);
            Assert.That(host.itemTable.ComparesAll, Is.True, "no readers");

            host.Join(0, new SmallGame());
            Assert.That(host.itemTable.ComparesAll, Is.False, "scanned");

            host.itemTable.Signal();
            Assert.That(host.itemTable.ComparesAll, Is.True, "signaled");
        }

        [Test]
        public void Item_With_A_Hash_Is_Written_Only_To_Be_Sent()
        {
            var writes = 0;
            var items = new Dictionary<ulong, string> { [1] = "a", [2] = "b" };
            var copy = new Dictionary<ulong, string>(items);
            var host = new Replicator();
            var client = new Replicator();
            host.AddMap("items", () => items, (item, into) =>
            {
                writes++;
                Codec.Write(item, into);
            }, Codec.Read, hash: item => (ulong)item[0]);
            client.AddMap("items", () => copy, Codec.Write, Codec.Read);
            client.Start(host.Join(0));
            host.Scan();
            Assert.That(writes, Is.Zero);
            items[1] = "c";
            items[2] = "b, not in the hash";

            host.Scan();
            client.Apply(host.Write(0));

            Assert.That(writes, Is.EqualTo(1));
            Assert.That(copy, Is.EqualTo(new Dictionary<ulong, string> { [1] = "c", [2] = "b" }));
        }

        [Test]
        public void Item_With_A_Hash_Is_Written_Once_For_All_Readers()
        {
            var writes = 0;
            var items = new Dictionary<ulong, string> { [1] = "a", [2] = "b" };
            var host = new Replicator();
            host.AddMap("items", () => items, (item, into) =>
            {
                writes++;
                Codec.Write(item, into);
            }, Codec.Read, hash: item => (ulong)item[0]);
            var copies = new List<Dictionary<ulong, string>>();
            var clients = new List<Replicator>();
            for (var i = 0; i < 3; i++)
            {
                var copy = new Dictionary<ulong, string>(items);
                var client = new Replicator();
                client.AddMap("items", () => copy, Codec.Write, Codec.Read);
                client.Start(host.Join(i));
                copies.Add(copy);
                clients.Add(client);
            }

            for (var round = 0; round < 2; round++)
            {
                writes = 0;
                items[1] = $"{round} first";
                items[2] = $"{round} second";
                host.Scan();
                for (var i = 0; i < 3; i++)
                {
                    // Changed after the first reader's update: the others get it as it is now.
                    items[2] = i == 0 ? items[2] : "third";
                    clients[i].Apply(host.Write(i));
                }

                Assert.That(writes, Is.EqualTo(3));
                Assert.That(copies.Select(copy => copy[1]), Is.All.EqualTo($"{round} first"));
                Assert.That(copies.Select(copy => copy[2]), Is.EqualTo(new[] { $"{round} second", "third", "third" }));
            }
        }

        private static SmallGame Host(int sweep, int rows, out SmallGame client)
        {
            var host = new SmallGame(itemSweep: sweep);
            for (var id = 1UL; id <= (ulong)rows; id++)
            {
                host.items[id] = "0";
            }

            client = new SmallGame();
            host.Join(0, client);
            return host;
        }
    }
}
