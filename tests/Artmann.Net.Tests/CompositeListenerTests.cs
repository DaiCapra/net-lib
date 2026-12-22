
namespace Artmann.Net.Tests
{
    public class CompositeListenerTests
    {
        [Test]
        public void Accepts_From_Every_Listener()
        {
            var first = new LoopbackListener();
            var second = new LoopbackListener();
            var composite = new CompositeListener(first, second);
            first.Connect();
            second.Connect();
            composite.Poll();

            var count = 0;
            while (composite.TryAccept(out _))
            {
                count++;
            }

            Assert.That(count, Is.EqualTo(2));
        }

        [Test]
        public void Nothing_Waiting_Accepts_Nothing()
        {
            var composite = new CompositeListener(new LoopbackListener(), new LoopbackListener());

            Assert.That(composite.TryAccept(out var link), Is.False);
            Assert.That(link, Is.Null);
        }

        [Test]
        public void Stop_Stops_Every_Listener()
        {
            var first = new LoopbackListener();
            var second = new LoopbackListener();
            var composite = new CompositeListener(first, second);
            first.Connect();
            second.Connect();

            composite.Stop();

            Assert.That(first.TryAccept(out _), Is.False);
            Assert.That(second.TryAccept(out _), Is.False);
        }

        [Test]
        public void No_Listeners_Is_Fine()
        {
            var composite = new CompositeListener();

            composite.Poll();
            composite.Stop();

            Assert.That(composite.TryAccept(out _), Is.False);
        }
    }
}
