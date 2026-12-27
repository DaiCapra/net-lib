namespace Artmann.Net.Server.Tests
{
    // ServerSetup's key: made when first asked for, unless one is set.
    public class ServerSetupTests
    {
        [Test]
        public void A_Setup_Keeps_The_Key_It_Made()
        {
            var setup = new ServerSetup();

            var key = setup.key;

            Assert.That(key, Is.Not.Null);
            Assert.That(setup.key, Is.SameAs(key));
        }

        [Test]
        public void A_Setup_Given_A_Key_Has_That_Key()
        {
            var key = SecureKey.Create();

            var setup = new ServerSetup { key = key };

            Assert.That(setup.key, Is.SameAs(key));
        }

        [Test]
        public void Two_Setups_Make_Keys_Of_Their_Own()
        {
            Assert.That(new ServerSetup().key.PublicKey, Is.Not.EqualTo(new ServerSetup().key.PublicKey));
        }
    }
}
