namespace Artmann.Net.Tests
{
    // MessagePack of values inside values, written by hand: a writer has a stack of its own to run out of.
    public static class NestedBytes
    {
        private const byte Nil = 0xC0;
        private const byte ArrayOfOne = 0x91;

        // A map of one, then the text "next".
        private static readonly byte[] NextIs = { 0x81, 0xA4, (byte)'n', (byte)'e', (byte)'x', (byte)'t' };

        public static byte[] Nodes(int depth)
        {
            return Enumerable.Repeat(NextIs, depth).SelectMany(bytes => bytes).Append(Nil).ToArray();
        }

        public static byte[] Arrays(int depth)
        {
            return Enumerable.Repeat(ArrayOfOne, depth).Append(Nil).ToArray();
        }

        public class Node
        {
            public Node next;
        }
    }
}
