using System.Collections.Generic;
using System.Reflection;

namespace Artmann.Net.Tests
{
    public class MessageSplitterTests
    {
        private const int Limit = 100;
        private const int MaxMessage = 10000;

        private readonly List<byte[]> _frames = new();

        [SetUp]
        public void Reset()
        {
            _frames.Clear();
        }

        [Test]
        public void Small_Message_Stays_In_One_Frame()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);

            Split(splitter, Bytes(10), _frames);

            Assert.That(_frames.Count, Is.EqualTo(1));
            Assert.That(_frames[0].Length, Is.LessThanOrEqualTo(Limit));
        }

        [Test]
        public void Small_Message_Joins_Back()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            var message = Bytes(10);
            Split(splitter, message, _frames);

            var result = Join(splitter, _frames[0], out var joined);

            Assert.That(result, Is.EqualTo(SplitResult.Message));
            Assert.That(joined, Is.EqualTo(message));
        }

        [Test]
        public void Empty_Message_Joins_Back()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            Split(splitter, new byte[0], _frames);

            var result = Join(splitter, _frames[0], out var joined);

            Assert.That(result, Is.EqualTo(SplitResult.Message));
            Assert.That(joined, Is.Empty);
        }

        [Test]
        public void Large_Message_Is_Split_Under_The_Limit()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);

            Split(splitter, Bytes(1000), _frames);

            Assert.That(_frames.Count, Is.GreaterThan(1));
            foreach (var frame in _frames)
            {
                Assert.That(frame.Length, Is.LessThanOrEqualTo(Limit));
            }
        }

        [Test]
        public void Large_Message_Joins_Back_After_The_Last_Frame()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            var message = Bytes(1000);
            Split(splitter, message, _frames);

            byte[] joined = null;
            for (var i = 0; i < _frames.Count; i++)
            {
                var result = Join(splitter, _frames[i], out joined);
                var isLast = i == _frames.Count - 1;
                Assert.That(result, Is.EqualTo(isLast ? SplitResult.Message : SplitResult.Partial));
            }

            Assert.That(joined, Is.EqualTo(message));
        }

        [Test]
        public void Two_Messages_In_A_Row_Join_Back()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            var first = Bytes(500);
            var second = Bytes(20);
            Split(splitter, first, _frames);
            Split(splitter, second, _frames);

            var joined = new List<byte[]>();
            foreach (var frame in _frames)
            {
                if (Join(splitter, frame, out var message) == SplitResult.Message)
                {
                    joined.Add(message);
                }
            }

            Assert.That(joined.Count, Is.EqualTo(2));
            Assert.That(joined[0], Is.EqualTo(first));
            Assert.That(joined[1], Is.EqualTo(second));
        }

        [Test]
        public void Empty_Frame_Is_Invalid()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);

            Assert.That(Join(splitter, new byte[0], out _), Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Unknown_Frame_Kind_Is_Invalid()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);

            Assert.That(Join(splitter, new byte[] { 9, 1, 2, 3 }, out _), Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Part_Out_Of_Order_Is_Invalid()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            Split(splitter, Bytes(1000), _frames);

            // The second frame first.
            Assert.That(Join(splitter, _frames[1], out _), Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Truncated_Part_Header_Is_Invalid()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            Split(splitter, Bytes(1000), _frames);
            var truncated = new byte[] { _frames[0][0], _frames[0][1] };

            Assert.That(Join(splitter, truncated, out _), Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Message_Over_The_Maximum_Is_Invalid()
        {
            var sender = new MessageSplitter(Limit, int.MaxValue);
            var receiver = new MessageSplitter(Limit, 500);
            Split(sender, Bytes(1000), _frames);

            var result = SplitResult.Partial;
            foreach (var frame in _frames)
            {
                result = Join(receiver, frame, out _);
                if (result == SplitResult.Invalid)
                {
                    break;
                }
            }

            Assert.That(result, Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Joining_Starts_Over_After_An_Invalid_Frame()
        {
            var splitter = new MessageSplitter(Limit, MaxMessage);
            Split(splitter, Bytes(1000), _frames);
            Join(splitter, _frames[0], out _);
            Join(splitter, new byte[] { 9 }, out _);
            var fresh = new List<byte[]>();
            Split(splitter, Bytes(5), fresh);

            Assert.That(Join(splitter, fresh[0], out _), Is.EqualTo(SplitResult.Message));
        }

        [Test]
        public void Host_Message_Over_16_MB_Joins_Back()
        {
            var sender = new MessageSplitter(MessageSplitter.DefaultLimit, NetProtocol.MaxHostMessageBytes);
            var receiver = new MessageSplitter(MessageSplitter.DefaultLimit, NetProtocol.MaxHostMessageBytes);
            var message = Bytes(17 * 1024 * 1024);
            Split(sender, message, _frames);

            byte[] joined = null;
            foreach (var frame in _frames)
            {
                Join(receiver, frame, out joined);
            }

            Assert.That(joined, Is.EqualTo(message));
        }

        [Test]
        public void Client_Message_Over_The_Client_Limit_Is_Invalid()
        {
            var sender = new MessageSplitter(MessageSplitter.DefaultLimit, NetProtocol.MaxHostMessageBytes);
            var receiver = new MessageSplitter(MessageSplitter.DefaultLimit, NetProtocol.MaxClientMessageBytes);
            Split(sender, Bytes(NetProtocol.MaxClientMessageBytes + 1), _frames);

            var result = SplitResult.Partial;
            foreach (var frame in _frames)
            {
                result = Join(receiver, frame, out _);
            }

            Assert.That(result, Is.EqualTo(SplitResult.Invalid));
        }

        // Two gigabytes came already: with no limit, one more part must not wrap the count around.
        [Test]
        public void Part_Past_What_An_Array_Can_Hold_Is_Invalid()
        {
            var splitter = new MessageSplitter(Limit, int.MaxValue);
            Split(splitter, Bytes(1000), _frames);
            Assert.That(Join(splitter, _frames[0], out _), Is.EqualTo(SplitResult.Partial));
            typeof(MessageSplitter).GetField("_received", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(splitter, int.MaxValue - 1);

            Assert.That(Join(splitter, _frames[1], out _), Is.EqualTo(SplitResult.Invalid));
        }

        [Test]
        public void Longest_Message_Takes_As_Many_Frames_As_It_Needs()
        {
            var splitter = new MessageSplitter(MessageSplitter.DefaultLimit, int.MaxValue);
            const int PartHeader = 5;

            var count = splitter.FrameCount(int.MaxValue);

            Assert.That((long)count * (splitter.Limit - PartHeader), Is.GreaterThanOrEqualTo(int.MaxValue));
        }

        // Every frame of the message, each in its own array.
        private static void Split(MessageSplitter splitter, byte[] message, List<byte[]> into)
        {
            var buffer = new byte[splitter.Limit];
            var count = splitter.FrameCount(message.Length);
            for (var i = 0; i < count; i++)
            {
                var length = splitter.WriteFrame(message, i, buffer);
                var frame = new byte[length];
                Array.Copy(buffer, frame, length);
                into.Add(frame);
            }
        }

        private static SplitResult Join(MessageSplitter splitter, byte[] frame, out byte[] message)
        {
            return splitter.Join(frame, frame.Length, out message);
        }

        private static byte[] Bytes(int length)
        {
            var bytes = new byte[length];
            for (var i = 0; i < length; i++)
            {
                bytes[i] = (byte)(i % 251);
            }

            return bytes;
        }
    }
}
