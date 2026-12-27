namespace Artmann.Net.Tests
{
    public class NetAddressTests
    {
        [TestCase("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
        [TestCase("2001:DB8:1:2::1", "2001:db8:1:2::/64")]
        [TestCase("fe80::1", "fe80::1")]
        [TestCase("fe80::1%12", "fe80::1")]
        [TestCase("FE80:0:0:0:1:2:3:4%eth0", "fe80::1:2:3:4")]
        [TestCase("febf::1", "febf::1")]
        [TestCase("fec0::1", "fec0::/64")]
        [TestCase("fe80::/64", "fe80::/64")]
        [TestCase("::1", "::/64")]
        [TestCase("::ffff:1.2.3.4", "1.2.3.4")]
        [TestCase("1.2.3.4", "1.2.3.4")]
        [TestCase(" 1.2.3.4 ", "1.2.3.4")]
        [TestCase("76561198000000000", "76561198000000000")]
        [TestCase("12345", "12345")]
        [TestCase("loopback", "loopback")]
        [TestCase("a.b.c.d", "a.b.c.d")]
        [TestCase("1.2.3.4/64", "1.2.3.4/64")]
        [TestCase("/64", "/64")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void Key_Of_An_Address(string? address, string key)
        {
            Assert.That(NetAddress.KeyOf(address), Is.EqualTo(key));
            Assert.That(NetAddress.KeyOf(key), Is.EqualTo(key));
        }

        [Test]
        public void Addresses_Of_Other_Networks_Have_Other_Keys()
        {
            Assert.That(NetAddress.KeyOf("2001:db8:1:3::1"), Is.Not.EqualTo(NetAddress.KeyOf("2001:db8:1:2::1")));
        }

        // Everyone on a LAN has the same link-local /64.
        [Test]
        public void Two_Players_On_A_Lan_Have_Two_Keys()
        {
            Assert.That(NetAddress.KeyOf("fe80::1%12"), Is.Not.EqualTo(NetAddress.KeyOf("fe80::2%12")));
        }
    }
}
