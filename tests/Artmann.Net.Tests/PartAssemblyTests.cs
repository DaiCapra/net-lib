namespace Artmann.Net.Tests
{
    // A world in parts. A host can send anything: bad parts are refused.
    public class PartAssemblyTests
    {
        [Test]
        public void Negative_Total_Is_Refused()
        {
            var assembly = new PartAssembly();

            var accepted = assembly.Add(Part(index: 0, count: 1, totalBytes: -1, bytes: new byte[] { 1 }));

            Assert.That(accepted, Is.False);
            Assert.That(assembly.Bytes, Is.Null);
        }

        [Test]
        public void Total_Above_Max_Is_Refused()
        {
            var assembly = new PartAssembly();

            var accepted = assembly.Add(Part(index: 0, count: 1, totalBytes: PartAssembly.MaxBytes + 1, bytes: new byte[] { 1 }));

            Assert.That(accepted, Is.False);
            Assert.That(assembly.Bytes, Is.Null);
        }

        [Test]
        public void Part_Larger_Than_Total_Is_Refused()
        {
            var assembly = new PartAssembly();

            var accepted = assembly.Add(Part(index: 0, count: 1, totalBytes: 2, bytes: new byte[] { 1, 2, 3 }));

            Assert.That(accepted, Is.False);
            Assert.That(assembly.Bytes, Is.Null);
        }

        [Test]
        public void Parts_Overflowing_Total_Are_Refused()
        {
            var assembly = new PartAssembly();
            assembly.Add(Part(index: 0, count: 2, totalBytes: 4, bytes: new byte[] { 1, 2 }));

            var accepted = assembly.Add(Part(index: 1, count: 2, totalBytes: 4, bytes: new byte[] { 3, 4, 5 }));

            Assert.That(accepted, Is.False);
            Assert.That(assembly.Bytes, Is.Null);
        }

        [Test]
        public void Out_Of_Order_Part_Is_Refused()
        {
            var assembly = new PartAssembly();
            assembly.Add(Part(index: 0, count: 3, totalBytes: 4, bytes: new byte[] { 1, 2 }));

            var accepted = assembly.Add(Part(index: 2, count: 3, totalBytes: 4, bytes: new byte[] { 3, 4 }));

            Assert.That(accepted, Is.False);
            Assert.That(assembly.Bytes, Is.Null);
        }

        [Test]
        public void Two_Part_Snapshot_Completes_With_Its_Bytes()
        {
            var assembly = new PartAssembly();

            var first = assembly.Add(Part(index: 0, count: 2, totalBytes: 4, bytes: new byte[] { 1, 2 }));
            var firstComplete = assembly.IsComplete;
            var second = assembly.Add(Part(index: 1, count: 2, totalBytes: 4, bytes: new byte[] { 3, 4 }));

            Assert.That(first, Is.True);
            Assert.That(firstComplete, Is.False);
            Assert.That(second, Is.True);
            Assert.That(assembly.IsComplete, Is.True);
            Assert.That(assembly.Bytes, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
        }

        private static SnapshotPartMessage Part(int index, int count, int totalBytes, byte[] bytes)
        {
            return new SnapshotPartMessage { index = index, count = count, totalBytes = totalBytes, bytes = bytes };
        }
    }
}
