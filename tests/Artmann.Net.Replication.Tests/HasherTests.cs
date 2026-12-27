using System.Text;

namespace Artmann.Net.Replication.Tests
{
    public class HasherTests
    {
        // From CPython's hash of bytes, which is SipHash-1-3, with PYTHONHASHSEED=0 (both keys 0).
        [TestCase("a", 4644417185603328019UL)]
        [TestCase("1234567", 11762668945129975425UL)]
        [TestCase("12345678", 3785724242978802311UL)]
        [TestCase("123456789abcdefghi", 9858398390252206931UL)]
        public void Hash_Is_SipHash(string text, ulong expected)
        {
            Assert.That(Hasher.Hash(Encoding.UTF8.GetBytes(text), 0, 0), Is.EqualTo(expected));
        }

        [Test]
        public void Hash_Depends_On_Both_Keys()
        {
            var bytes = Encoding.UTF8.GetBytes("a sign");
            var hashes = new[] { Hasher.Hash(bytes, 0, 0), Hasher.Hash(bytes, 1, 0), Hasher.Hash(bytes, 0, 1) };

            Assert.That(hashes, Is.Unique);
        }

        // Without a key of its own, a process would hash as anyone can.
        [Test]
        public void Hash_Has_A_Key()
        {
            var bytes = Encoding.UTF8.GetBytes("a sign");

            Assert.That(Hasher.Hash(bytes), Is.Not.EqualTo(Hasher.Hash(bytes, 0, 0)));
        }
    }
}
