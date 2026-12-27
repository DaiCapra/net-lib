namespace Artmann.Net.Server.Tests
{
    public class MainThreadTests
    {
        [Test]
        public void Disposing_A_Failed_Replacement_Restores_The_Active_Context()
        {
            var original = SynchronizationContext.Current;
            var active = new MainThread();
            var replacement = new MainThread();
            try
            {
                active.Install();
                replacement.Install();
                replacement.Dispose();
                Assert.That(SynchronizationContext.Current, Is.SameAs(active));
                active.Dispose();
                Assert.That(SynchronizationContext.Current, Is.SameAs(original));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(original);
            }
        }

        [Test]
        public void Disposing_Nested_Contexts_Skips_A_Previously_Disposed_Context()
        {
            var original = SynchronizationContext.Current;
            var old = new MainThread();
            var replacement = new MainThread();
            try
            {
                old.Install();
                replacement.Install();
                old.Dispose();
                Assert.That(SynchronizationContext.Current, Is.SameAs(replacement));
                replacement.Dispose();
                Assert.That(SynchronizationContext.Current, Is.SameAs(original));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(original);
            }
        }

        [Test]
        public void Uninstall_Gives_The_Thread_Back()
        {
            var original = SynchronizationContext.Current;
            var thread = new MainThread();
            thread.Install();

            thread.Uninstall();

            Assert.That(SynchronizationContext.Current, Is.SameAs(original));
        }

        [Test]
        public void Work_That_Queues_Itself_Again_Runs_Once_A_Pump()
        {
            var thread = new MainThread();
            var runs = 0;
            void Again(object state)
            {
                runs++;
                thread.Post(Again, null);
            }

            thread.Post(Again, null);
            thread.Pump();
            Assert.That(runs, Is.EqualTo(1));
            thread.Pump();
            Assert.That(runs, Is.EqualTo(2));
        }

        // The wait may be for a save's write.
        [Test]
        public void Work_That_Fails_During_A_Wait_Does_Not_End_It()
        {
            var thread = new MainThread();
            var write = new TaskCompletionSource<bool>();
            thread.Post(_ => throw new InvalidOperationException("first"), null);
            thread.Post(_ => throw new InvalidOperationException("second"), null);
            thread.Post(_ => write.SetResult(true), null);

            Assert.That(thread.Wait(write.Task), Is.True);

            Assert.That(thread.Pump, Throws.InvalidOperationException.With.Message.EqualTo("first"));
            Assert.That(thread.Pump, Throws.InvalidOperationException.With.Message.EqualTo("second"));
            Assert.That(thread.Pump, Throws.Nothing);
        }

        [Test]
        public void Wait_Throws_The_Error_Of_Its_Own_Task()
        {
            var thread = new MainThread();

            Assert.That(() => thread.Wait(Task.FromException<bool>(new IOException("disk full"))), Throws.InstanceOf<IOException>());
        }

        [Test]
        public void Send_Runs_At_Once_And_Only_On_The_Main_Thread()
        {
            var original = SynchronizationContext.Current;
            var thread = new MainThread();
            var runs = 0;
            try
            {
                thread.Install();
                thread.Send(_ => runs++, null);
                Exception thrown = null;
                var other = new Thread(() => thrown = Assert.Catch(() => thread.Send(_ => runs++, null)));
                other.Start();
                other.Join();

                Assert.That(thrown, Is.InstanceOf<NotSupportedException>());
                Assert.That(runs, Is.EqualTo(1));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(original);
            }
        }
    }
}
