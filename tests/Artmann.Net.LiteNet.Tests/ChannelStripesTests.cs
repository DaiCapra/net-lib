using System.Collections.Generic;
using System.Linq;

namespace Artmann.Net.LiteNet.Tests
{
    public class ChannelStripesTests
    {
        private const int MaxBytes = 64 * 1024 * 1024;

        private class Frame
        {
            public byte channel;
            public byte[] bytes;
        }

        private class Recorder : IFrameSender
        {
            public readonly List<Frame> frames = new();

            public void SendFrame(byte channel, byte[] frame, int length)
            {
                frames.Add(new Frame { channel = channel, bytes = frame.Take(length).ToArray() });
            }
        }

        // One reliable channel moves about 2 MB/s, so a world download goes over all of them.
        [Test]
        public void Large_Message_Uses_Every_Channel()
        {
            var sender = new ChannelStripes(MaxBytes);
            var recorder = new Recorder();

            sender.Send(Message(1024 * 1024, 1), recorder);

            var channels = recorder.frames.Select(f => f.channel).Distinct().Count();
            Assert.That(channels, Is.EqualTo(ChannelStripes.Channels));
        }

        [Test]
        public void Messages_Arrive_Whole_And_In_Order()
        {
            var sent = new[] { Message(10, 1), Message(3 * 1024 * 1024, 2), Message(5, 3), Message(200 * 1024, 4) };

            var received = Deliver(sent, Send(sent));

            Assert.That(received, Is.EqualTo(sent));
        }

        // Each channel keeps its own order, but channels overtake each other.
        [Test]
        public void Channels_Arriving_Out_Of_Step_Keep_The_Order()
        {
            var sent = new[] { Message(10, 1), Message(3 * 1024 * 1024, 2), Message(5, 3) };
            var frames = Send(sent);
            var scrambled = frames.OrderByDescending(f => f.channel).ToList();

            var received = Deliver(sent, scrambled);

            Assert.That(received, Is.EqualTo(sent));
        }

        [Test]
        public void Garbage_Frame_Is_Refused()
        {
            var receiver = new ChannelStripes(MaxBytes);
            var garbage = new byte[] { 9, 1, 2 };

            var ok = receiver.Receive(0, garbage, 0, garbage.Length);

            Assert.That(ok, Is.False);
        }

        [Test]
        public void Message_Over_The_Limit_Is_Refused()
        {
            var sender = new ChannelStripes(MaxBytes);
            var recorder = new Recorder();
            sender.Send(Message(1024 * 1024, 1), recorder);
            var receiver = new ChannelStripes(512 * 1024);

            var ok = true;
            foreach (var frame in recorder.frames)
            {
                ok &= receiver.Receive(frame.channel, frame.bytes, 0, frame.bytes.Length);
            }

            Assert.That(ok, Is.False);
        }

        // A far end that never sends on the channel being read can't fill memory.
        [Test]
        public void Frames_Held_Ahead_Are_Capped()
        {
            var receiver = new ChannelStripes(100 * 1024);
            var frame = new byte[60 * 1024];

            var held = 0;
            while (held <= ChannelStripes.MinEarlyBytes && receiver.Receive(1, frame, 0, frame.Length))
            {
                held += frame.Length;
            }

            Assert.That(held, Is.InRange(ChannelStripes.MinEarlyBytes / 2, ChannelStripes.MinEarlyBytes));
        }

        // Many small messages behind one lost packet are not a far end gone bad.
        [Test]
        public void Small_Messages_Ahead_May_Pass_The_Message_Limit()
        {
            var sent = Enumerable.Range(0, 200).Select(i => Message(100, (byte)i)).ToArray();
            var frames = Send(sent);
            var receiver = new ChannelStripes(1024);

            var late = frames.Where(f => f.channel == 0);
            var ok = true;
            foreach (var frame in frames.Where(f => f.channel != 0).Concat(late))
            {
                ok &= receiver.Receive(frame.channel, frame.bytes, 0, frame.bytes.Length);
            }

            var received = new List<byte[]>();
            while (receiver.TryTake(out var message))
            {
                received.Add(message);
            }

            Assert.That(ok, Is.True);
            Assert.That(received, Is.EqualTo(sent));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void Empty_Frame_Is_Refused(byte channel)
        {
            var receiver = new ChannelStripes(MaxBytes);

            Assert.That(receiver.Receive(channel, new byte[1], 0, 0), Is.False);
        }

        private static List<Frame> Send(byte[][] messages)
        {
            var sender = new ChannelStripes(MaxBytes);
            var recorder = new Recorder();
            foreach (var message in messages)
            {
                sender.Send(message, recorder);
            }

            return recorder.frames;
        }

        private static List<byte[]> Deliver(byte[][] sent, List<Frame> frames)
        {
            var receiver = new ChannelStripes(MaxBytes);
            foreach (var frame in frames)
            {
                // Offset by one, as a reader's buffer would be.
                var buffer = new byte[frame.bytes.Length + 1];
                frame.bytes.CopyTo(buffer, 1);
                Assert.That(receiver.Receive(frame.channel, buffer, 1, frame.bytes.Length), Is.True);
            }

            var received = new List<byte[]>();
            while (receiver.TryTake(out var message))
            {
                received.Add(message);
            }

            Assert.That(received.Count, Is.EqualTo(sent.Length));
            return received;
        }

        private static byte[] Message(int length, byte seed)
        {
            var message = new byte[length];
            for (var i = 0; i < length; i++)
            {
                message[i] = (byte)(seed + i * 7);
            }

            return message;
        }
    }
}
