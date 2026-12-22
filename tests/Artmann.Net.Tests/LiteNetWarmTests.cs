using System;

using Artmann.Net.LiteNet;

namespace Artmann.Net.Tests
{
    public class LiteNetWarmTests
    {
        [Test]
        public void Warm_Completes_And_A_Listener_Starts_After_It()
        {
            var warm = LiteNetListener.Warm();

            Assert.That(warm.Wait(TimeSpan.FromSeconds(5)), Is.True, "warm-up did not finish");

            var listener = new LiteNetListener("test");
            try
            {
                Assert.That(listener.Start(0, localOnly: true), Is.True, "could not open a UDP port after warm-up");
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
