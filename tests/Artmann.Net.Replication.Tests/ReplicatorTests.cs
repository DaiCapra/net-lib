using System.Buffers;
using System.Text;

namespace Artmann.Net.Replication.Tests
{
    public class ReplicatorTests
    {
        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(3, false)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        [TestCase(3, true)]
        public void Clients_Converge_After_Random_Edits(int seed, bool isThrowing)
        {
            var random = new Random(seed);
            var host = new SmallGame(unitsPerUpdate: 2, itemSweep: 4, thingsPerUpdate: 3);
            var clients = new[] { new SmallGame(), new SmallGame() };
            host.Join(0, clients[0]);
            for (var round = 0; round < 500; round++)
            {
                if (round == 100)
                {
                    host.Join(1, clients[1]);
                }

                for (var edit = random.Next(5); edit > 0; edit--)
                {
                    Edit(host, random);
                }

                // Readers skip rounds, and edits land between the scan and the write.
                Try(host, isThrowing && random.Next(4) == 0, () => host.replicator.Scan());
                Edit(host, random);
                for (var i = 0; i < (round < 100 ? 1 : 2); i++)
                {
                    if (random.Next(3) > 0)
                    {
                        Try(host, isThrowing && random.Next(4) == 0, () => host.Send(i, clients[i]));
                    }
                }
            }

            for (var round = 0; round < 30; round++)
            {
                host.Round(clients);
            }

            Assert.That(clients[0].Dump(), Is.EqualTo(host.Dump()));
            Assert.That(clients[1].Dump(), Is.EqualTo(host.Dump()));
            host.replicator.Scan();
            Assert.That(host.replicator.Write(0), Is.Null);
            Assert.That(host.replicator.PendingRemovals, Is.Zero);
        }

        // Fails only when a row with the part is written.
        private static void Try(SmallGame host, bool isFailing, Action action)
        {
            if (!isFailing)
            {
                action();
                return;
            }

            host.things.failing.Add("part1");
            try
            {
                action();
            }
            catch (InvalidOperationException)
            {
            }

            host.things.failing.Clear();
        }

        // Few ids and values, so rows often come back and go back to what they were.
        private static void Edit(SmallGame host, Random random)
        {
            var id = (ulong)random.Next(1, 12);
            var text = random.Next(3).ToString();
            switch (random.Next(8))
            {
                case 0:
                    host.units.Set(id, text);
                    break;
                case 1:
                    if (host.units.rows.ContainsKey(id))
                    {
                        host.units.Drop(id);
                    }

                    break;
                case 2:
                    host.items[id] = text;
                    break;
                case 3:
                    host.items.Remove(id);
                    break;
                case 4:
                case 5:
                    host.things.Set(id, $"part{random.Next(3)}", text);
                    break;
                case 6:
                    if (host.things.rows.TryGetValue(id, out var parts) && random.Next(2) == 0)
                    {
                        parts.Remove($"part{random.Next(3)}");
                    }
                    else
                    {
                        host.things.rows.Remove(id);
                    }

                    break;
                default:
                    host.weather = text;
                    break;
            }
        }

        [Test]
        public void Nothing_Changed_Gives_No_Update()
        {
            var host = new SmallGame();
            host.items[1] = "a";
            var client = new SmallGame();
            host.Join(0, client);

            host.replicator.Scan();

            Assert.That(host.replicator.Write(0), Is.Null);
        }

        [Test]
        public void Quiet_Rounds_Leave_No_Version_Gap()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.Round(client);
            host.Round(client);
            host.weather = "rain";

            host.Round(client);

            Assert.That(client.weather, Is.EqualTo("rain"));
            Assert.That(client.log.errors, Is.Empty);
        }

        [Test]
        public void Late_Joiner_Gets_Only_What_Changed_After_Its_Join()
        {
            var host = new SmallGame();
            var first = new SmallGame();
            var late = new SmallGame();
            host.items[1] = "a";
            host.Join(0, first);
            host.items[2] = "b";
            host.weather = "rain";
            host.chat.Send("before");
            host.Join(1, late);
            host.items[3] = "c";
            host.items[1] = "a2";

            host.Round(first, late);

            Assert.That(late.calls, Is.EqualTo(new[] { "changed 1 a a2", "added 3 c", "applied" }));
            Assert.That(first.Dump(), Is.EqualTo(host.Dump()));
            Assert.That(first.calls, Does.Contain("chat before"));
        }

        [Test]
        public void Change_Undone_After_A_Join_Reaches_The_Joiner()
        {
            var host = new SmallGame(itemSweep: 0);
            host.items[1] = "a";
            host.Join(0, new SmallGame());
            var late = new SmallGame();
            host.items[1] = "b";
            host.Join(1, late);
            host.items[1] = "a";
            host.itemTable.Touch(1);

            host.replicator.Scan();
            host.Send(1, late);

            Assert.That(late.items[1], Is.EqualTo("a"));
        }

        [Test]
        public void Readers_At_Different_Cursors_Each_Get_Their_Share()
        {
            var host = new SmallGame();
            var fast = new SmallGame();
            var slow = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.Join(0, fast);
            host.Join(1, slow);
            host.things.Set(1, "a", "1");
            host.Round(fast);
            host.things.Set(1, "b", "1");

            host.Round(fast, slow);

            Assert.That(fast.things.calls, Is.EqualTo(new[] { "changed 1 a", "changed 1 b" }));
            Assert.That(slow.things.calls, Is.EqualTo(new[] { "changed 1 a b" }));
        }

        [Test]
        public void More_Readers_Do_Not_Compare_More()
        {
            var host = new SmallGame();
            host.items[1] = "a";
            host.items[2] = "b";
            host.Join(0, new SmallGame());
            host.Join(1, new SmallGame());

            host.replicator.Scan();
            host.replicator.Write(0);
            host.replicator.Write(1);

            Assert.That(host.itemTable.LastScanRows, Is.EqualTo(2));
        }

        [Test]
        public void Removed_Row_Reaches_A_Reader_That_Had_It()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.items[1] = "a";
            host.Join(0, client);
            host.items.Remove(1);

            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "removed 1 a", "applied" }));
        }

        // A new row may stand where a removed one stood.
        [Test]
        public void Removed_Row_Goes_Before_A_New_One_Comes()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.items[5] = "a";
            host.Join(0, client);
            host.items.Remove(5);
            host.items[2] = "b";

            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "removed 5 a", "added 2 b", "applied" }));
        }

        [Test]
        public void Row_That_Came_And_Went_Is_Never_Sent()
        {
            var host = new SmallGame();
            host.Join(0, new SmallGame());
            host.items[1] = "a";
            host.replicator.Scan();
            host.items.Remove(1);
            host.replicator.Scan();

            Assert.That(host.replicator.Write(0), Is.Null);
        }

        [Test]
        public void Row_Back_Under_Its_Old_Id_Is_Sent_Whole()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.things.Set(1, "a", "0");
            host.things.Set(1, "b", "0");
            host.Join(0, client);
            host.things.rows.Remove(1);
            host.replicator.Scan();
            host.things.Set(1, "c", "0");

            host.Round(client);

            Assert.That(client.things.calls, Is.EqualTo(new[] { "changed 1 c" }));
            Assert.That(client.things.Dump(), Is.EqualTo("1: c=0"));
        }

        [Test]
        public void Removals_Are_Kept_Until_Every_Reader_Has_Passed_Them()
        {
            var host = new SmallGame();
            host.items[1] = "a";
            host.Join(0, new SmallGame());
            host.Join(1, new SmallGame());
            host.items.Remove(1);
            host.replicator.Scan();
            host.replicator.Write(0);
            host.replicator.Scan();
            Assert.That(host.replicator.PendingRemovals, Is.EqualTo(1));

            host.replicator.Write(1);
            host.replicator.Scan();

            Assert.That(host.replicator.PendingRemovals, Is.Zero);
        }

        [Test]
        public void Nothing_Is_Kept_Or_Compared_Without_Readers()
        {
            var host = new SmallGame();
            host.items[1] = "a";
            host.Join(0, new SmallGame());
            host.items.Remove(1);
            host.replicator.Scan();
            host.chat.Send("hello");

            host.replicator.Leave(0);
            host.chat.Send("nobody");
            host.replicator.Scan();

            Assert.That(host.replicator.PendingRemovals, Is.Zero);
            Assert.That(host.replicator.PendingMessages, Is.Zero);
            Assert.That(host.units.pruned, Is.EqualTo(ulong.MaxValue));
        }

        [Test]
        public void Rows_Over_The_Limit_Wait_And_Go_Out_As_They_Are_Then()
        {
            var host = new SmallGame(unitsPerUpdate: 2);
            var client = new SmallGame();
            host.Join(0, client);
            for (var id = 1UL; id <= 5; id++)
            {
                host.units.Set(id, "old");
            }

            host.Round(client);
            Assert.That(client.units.rows.Keys, Is.EqualTo(new[] { 1, 2 }));

            host.units.Set(5, "new");
            host.units.Drop(3);
            host.Round(client);
            Assert.That(client.units.rows.Keys, Is.EqualTo(new[] { 1, 2, 4, 5 }));
            Assert.That(client.units.rows[5], Is.EqualTo("new"));

            host.replicator.Scan();
            Assert.That(host.replicator.Write(0), Is.Null);
        }

        [Test]
        public void Waiting_Row_Is_Written_With_Its_Changes_Since_It_Began_To_Wait()
        {
            var host = new SmallGame(unitsPerUpdate: 1);
            host.units.Set(1, "a");
            host.units.Set(2, "b");
            var client = new SmallGame();
            host.Join(0, client);
            var joined = host.replicator.NextVersion - 1;
            host.units.Set(1, "a2");
            host.units.Set(2, "b2");
            host.Round(client);

            host.Round(client);

            Assert.That(client.units.calls, Does.Contain($"units part 2 b2@{joined}"));
            Assert.That(host.units.pruned, Is.EqualTo(joined));
        }

        [Test]
        public void New_Row_Is_Whole_And_A_Known_One_Is_Not_Unless_The_Table_Says_So()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.units.Set(1, "a");
            host.units.Set(2, "b");
            host.units.alwaysWhole.Add(2);
            host.Join(0, client);
            var joined = host.replicator.NextVersion - 1;
            host.units.Set(1, "a");
            host.units.Set(2, "b");
            host.units.Set(3, "c");

            host.Round(client);

            Assert.That(client.units.calls, Is.EqualTo(new[]
            {
                $"units part 1 a@{joined}", $"units whole 2 b@{joined}", $"units whole 3 c@{joined}", "units applied",
            }));
        }

        [Test]
        public void Client_Applies_In_Declared_Order_Then_Messages()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            client.units.calls.Clear();
            host.items[1] = "a";
            host.items[5] = "e";
            host.Join(0, client);
            host.chat.Send("one");
            host.weather = "rain";
            host.items[9] = "i";
            host.items[5] = "e2";
            host.items.Remove(1);
            host.chat.Send("two");

            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[]
            {
                "removed 1 a", "changed 5 e e2", "added 9 i", "applied", "weather rain", "chat one", "chat two",
            }));
        }

        [Test]
        public void Messages_Arrive_Once()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.chat.Send("one");
            host.Round(client);
            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "chat one" }));
            Assert.That(host.replicator.PendingMessages, Is.Zero);
        }

        [Test]
        public void Message_Sent_After_The_Scan_Waits_For_The_State_It_Is_About()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.replicator.Scan();
            host.items[1] = "a";
            host.chat.Send("look at 1");

            Assert.That(host.replicator.Write(0), Is.Null);
            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "added 1 a", "applied", "chat look at 1" }));
        }

        [Test]
        public void Always_Value_Goes_With_Every_Update()
        {
            var tick = 7;
            var received = new List<string>();
            var host = new Replicator();
            var client = new Replicator();
            host.AddValue("tick", into => Codec.Write(tick.ToString(), into), null, always: true);
            client.AddValue("tick", null, bytes => received.Add(Codec.Read(bytes)), always: true);
            client.Start(host.Join(0));

            for (var i = 0; i < 2; i++)
            {
                host.Scan();
                Assert.That(client.Apply(host.Write(0)), Is.True);
            }

            Assert.That(received, Is.EqualTo(new[] { "7", "7" }));
        }

        [Test]
        public void Value_With_A_Hash_Is_Written_Only_When_The_Hash_Changed()
        {
            var version = 1UL;
            var writes = 0;
            var host = new Replicator();
            host.AddValue("track", into => writes++, null, hash: () => version);
            host.Join(0);
            host.Scan();
            Assert.That(writes, Is.EqualTo(1));

            version = 2;
            host.Scan();

            Assert.That(writes, Is.EqualTo(2));
        }

        [Test]
        public void Value_On_Signal_Is_Looked_At_Only_After_One()
        {
            var text = "a";
            var received = new List<string>();
            var host = new Replicator();
            var client = new Replicator();
            var value = host.AddValue("text", into => Codec.Write(text, into), null, onSignal: true);
            client.AddValue("text", null, bytes => received.Add(Codec.Read(bytes)));
            client.Start(host.Join(0));
            var checks = host.ChecksOf("text");
            text = "b";
            host.Scan();
            Assert.That(host.Write(0), Is.Null);
            Assert.That(host.ChecksOf("text"), Is.EqualTo(checks));

            value.Signal();
            host.Scan();
            client.Apply(host.Write(0));

            Assert.That(received, Is.EqualTo(new[] { "b" }));
            Assert.That(host.ChecksOf("text"), Is.EqualTo(checks + 1));
        }

        [Test]
        public void Value_Signaled_While_It_Is_Written_Is_Looked_At_Again()
        {
            var text = "a";
            var host = new Replicator();
            ReplicatedValue value = null;
            value = host.AddValue("text", into =>
            {
                Codec.Write(text, into);
                if (text == "b")
                {
                    text = "c";
                    value.Signal();
                }
            }, null, onSignal: true);
            host.Join(0);
            text = "b";
            value.Signal();
            host.Scan();
            host.Write(0);
            var checks = host.ChecksOf("text");

            host.Scan();

            Assert.That(host.Write(0), Is.Not.Null);
            host.Scan();
            Assert.That(host.ChecksOf("text"), Is.EqualTo(checks + 1));
        }

        // The snapshot has the change, though neither a signal nor the hash told of it.
        [Test]
        public void Join_Looks_At_Every_Value()
        {
            var text = "a";
            var host = new Replicator();
            host.AddValue("hashed", into => Codec.Write(text, into), null, hash: () => 1);
            host.AddValue("signaled", into => Codec.Write(text, into), null, onSignal: true);
            host.Join(0);
            text = "b";

            host.Join(1);

            Assert.That(Replicator.PartsOf(host.Write(0)).Select(part => part.Name), Is.EqualTo(new[] { "hashed", "signaled" }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Value_That_Threw_In_A_Scan_Is_Looked_At_Again(bool onSignal)
        {
            var text = "a";
            var isFailing = false;
            var host = new Replicator();
            var value = host.AddValue("text", into =>
            {
                if (isFailing)
                {
                    throw new InvalidOperationException("Failing value.");
                }

                Codec.Write(text, into);
            }, null, hash: onSignal ? null : () => text[0], onSignal: onSignal);
            host.Join(0);
            text = "b";
            if (onSignal)
            {
                value.Signal();
            }

            isFailing = true;
            Assert.Throws<InvalidOperationException>(() => host.Scan());
            isFailing = false;

            host.Scan();

            Assert.That(host.Write(0), Is.Not.Null);
            host.Scan();
            Assert.That(host.Write(0), Is.Null);
        }

        // The items and two rows of the same table were written before the row that throws.
        [Test]
        public void Update_That_Threw_Is_In_The_Next_One()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.items[1] = "a";
            host.things.Set(1, "a", "0");
            host.Join(0, client);
            host.items.Remove(1);
            host.items[2] = "b";
            host.things.rows.Remove(1);
            host.things.Set(2, "a", "0");
            host.things.Set(3, "bad", "0");
            host.replicator.Scan();
            host.things.failing.Add("bad");
            Assert.Throws<InvalidOperationException>(() => host.replicator.Write(0));
            host.things.failing.Clear();

            host.Round(client);

            Assert.That(client.calls, Is.EqualTo(new[] { "removed 1 a", "added 2 b", "applied" }));
            Assert.That(client.things.calls, Is.EqualTo(new[] { "removed 1", "added 2 a", "added 3 bad" }));
        }

        [Test]
        public void Waiting_Rows_Of_An_Update_That_Threw_Wait_On()
        {
            var host = new SmallGame(unitsPerUpdate: 1, thingsPerUpdate: 1);
            var client = new SmallGame();
            for (var id = 1UL; id <= 3; id++)
            {
                host.units.Set(id, "old");
                host.things.Set(id, "a", "old");
            }

            host.Join(0, client);
            for (var id = 1UL; id <= 3; id++)
            {
                host.units.Set(id, "new");
                host.things.Set(id, "a", "new");
            }

            host.Round(client);
            host.replicator.Scan();
            host.things.failing.Add("a");
            Assert.Throws<InvalidOperationException>(() => host.replicator.Write(0));
            host.things.failing.Clear();

            host.Round(client);
            host.Round(client);

            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Checks_Count_The_Rows_Of_Every_Table()
        {
            var host = new SmallGame();
            host.items[1] = "a";
            host.items[2] = "b";
            host.things.Set(1, "part", "t");
            host.Join(0, new SmallGame());
            var checks = host.replicator.ChecksOf("items");

            host.replicator.Scan();

            Assert.That(host.replicator.LastScanRows, Is.EqualTo(3));
            Assert.That(host.replicator.ChecksOf("items"), Is.EqualTo(checks + 2));
        }

        [Test]
        public void Parts_Of_An_Update_Are_Named_With_Their_Sizes()
        {
            var host = new SmallGame();
            host.Join(0, new SmallGame());
            host.weather = "rain";
            host.chat.Send("hello");
            host.replicator.Scan();
            var update = host.replicator.Write(0);

            Assert.That(Replicator.PartsOf(update), Is.EqualTo(new[] { new UpdatePart("weather", 4, false), new UpdatePart("chat", 5, true) }));
            Assert.That(Replicator.PartsOf(update.AsSpan(0, update.Length - 1)), Is.Null);
        }

        // One more than the largest count is 0 again.
        [Test]
        public void Counts_That_Wrap_Around_Can_Not_Be_Read()
        {
            var update = new ArrayBufferWriter<byte>();
            foreach (var number in new[] { 2UL, 1UL, 2UL, 0UL, ulong.MaxValue, 1UL })
            {
                Wire.WriteVarint(update, number);
            }

            Assert.That(Replicator.TryReadVersions(update.WrittenSpan, out _, out _), Is.True);
            Assert.That(Replicator.PartsOf(update.WrittenSpan), Is.Null);
        }

        [Test]
        public void Versions_Of_An_Update_Follow_Each_Other()
        {
            var host = new SmallGame();
            var joined = host.replicator.Join(0);
            host.weather = "rain";
            host.replicator.Scan();
            var first = host.replicator.Write(0);
            host.weather = "snow";
            host.replicator.Scan();
            var second = host.replicator.Write(0);

            Assert.That(Replicator.TryReadVersions(first, out var from, out var to), Is.True);
            Assert.That(from, Is.EqualTo(joined));
            Assert.That(to, Is.GreaterThan(from));
            Assert.That(Replicator.TryReadVersions(second, out var next, out _), Is.True);
            Assert.That(next, Is.EqualTo(to));
            Assert.That(Replicator.TryReadVersions(first.AsSpan(0, 1), out _, out _), Is.False);
        }

        [Test]
        public void Version_Gap_Is_Logged_And_The_Update_Still_Applied()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.items[1] = "lost";
            host.replicator.Scan();
            host.replicator.Write(0);
            host.items[2] = "b";
            host.replicator.Scan();

            var isFine = client.replicator.Apply(host.replicator.Write(0));

            Assert.That(isFine, Is.False);
            Assert.That(client.log.errors.Single(), Does.StartWith("Version gap"));
            Assert.That(client.items.Keys, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void Unknown_Names_Are_Logged_And_The_Rest_Is_Applied()
        {
            var host = new SmallGame();
            host.replicator.AddValue("extra", into => Codec.Write(host.weather, into), null);
            var extra = host.replicator.AddChannel<string>("extra channel", Codec.Write, Codec.Read);
            var client = new SmallGame();
            host.Join(0, client);
            host.weather = "rain";
            extra.Send("x");
            host.chat.Send("hello");
            host.replicator.Scan();

            var isFine = client.replicator.Apply(host.replicator.Write(0));

            Assert.That(isFine, Is.False);
            Assert.That(client.log.errors, Has.Count.EqualTo(2));
            Assert.That(client.log.errors[0], Does.Contain("'extra'"));
            Assert.That(client.log.errors[1], Does.Contain("'extra channel'"));
            Assert.That(client.calls, Is.EqualTo(new[] { "weather rain", "chat hello" }));
        }

        // Cut anywhere, an update is refused as a whole: logged, and the client's state is as before.
        [Test]
        public void Truncated_Update_Is_Not_Applied_At_All()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.items[1] = "a";
            host.Join(0, client);
            host.items[1] = "a2";
            host.items[2] = "b";
            host.units.Set(1, "u");
            host.things.Set(1, "part", "t");
            host.weather = "rain";
            host.chat.Send("one");
            host.chat.Send("two");
            host.replicator.Scan();
            var update = host.replicator.Write(0);
            var before = client.Dump();

            for (var length = 0; length < update.Length; length++)
            {
                client.log.errors.Clear();
                Assert.That(client.replicator.Apply(update.AsSpan(0, length)), Is.False);
                Assert.That(client.log.errors, Has.Count.EqualTo(1));
            }

            Assert.That(client.Dump(), Is.EqualTo(before));
            Assert.That(client.calls, Is.Empty);
            Assert.That(client.replicator.Apply(update), Is.True);
            Assert.That(client.Dump(), Is.EqualTo(host.Dump()));
        }

        [Test]
        public void Garbage_Never_Throws()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            host.Join(0, client);
            host.items[1] = "a";
            host.things.Set(1, "part", "t");
            host.chat.Send("one");
            host.replicator.Scan();
            var update = host.replicator.Write(0);
            var random = new Random(1);

            for (var i = 0; i < 5000; i++)
            {
                var broken = (byte[])update.Clone();
                broken[random.Next(broken.Length)] = (byte)random.Next(256);
                broken[random.Next(broken.Length)] = (byte)random.Next(256);
                Assert.DoesNotThrow(() => client.replicator.Apply(broken));
            }
        }

        [Test]
        public void Row_That_Fails_Is_Logged_And_The_Others_Are_Applied()
        {
            var host = new SmallGame();
            var client = new SmallGame();
            client.units.failing.Add(1);
            host.Join(0, client);
            host.units.Set(1, "a");
            host.units.Set(2, "b");
            host.replicator.Scan();

            var isFine = client.replicator.Apply(host.replicator.Write(0));

            Assert.That(isFine, Is.False);
            Assert.That(client.log.errors.Single(), Does.StartWith("Row 1 of 'units'"));
            Assert.That(client.units.rows.Keys, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void Update_Before_Start_Is_Refused()
        {
            var host = new SmallGame();
            host.Join(0, new SmallGame());
            host.weather = "rain";
            host.replicator.Scan();
            var client = new SmallGame();

            Assert.That(client.replicator.Apply(host.replicator.Write(0)), Is.False);
            Assert.That(client.weather, Is.EqualTo("sun"));
        }

        [Test]
        public void Part_Name_Is_Sent_Once_However_Many_Rows_Use_It()
        {
            var host = new SmallGame();
            host.Join(0, new SmallGame());
            for (var id = 1UL; id <= 20; id++)
            {
                host.things.Set(id, "position", "0");
            }

            host.replicator.Scan();

            var text = Encoding.Latin1.GetString(host.replicator.Write(0));
            Assert.That(text.Split("position"), Has.Length.EqualTo(2));
        }
    }
}
