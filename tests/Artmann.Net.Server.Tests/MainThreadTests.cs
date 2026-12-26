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
    }
}
