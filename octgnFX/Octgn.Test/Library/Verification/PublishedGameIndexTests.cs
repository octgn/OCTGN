using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class PublishedGameIndexTests
    {
        private static readonly Guid GameId = Guid.Parse("844d5fe3-bdb5-4ad2-ba83-88c2c2db6d88");
        private static readonly Version V1 = new Version(1, 0, 0, 0);
        private static readonly Version V2 = new Version(2, 0, 0, 0);

        private string _folder;
        private string _file;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "published-game-index-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _file = Path.Combine(_folder, "kept", "published-games.txt");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_folder, true);
            }
            catch (IOException)
            {
            }
        }

        private static PublishedGame Copy(char digit)
        {
            PublishedGame published;
            Assert.IsTrue(PublishedGame.TryKnown(GameManifest.CurrentFormat + ":" + new string(digit, 64), out published));
            return published;
        }

        [Test]
        public void AnEntry_IsThereForTheNextIndexOnTheSameFile()
        {
            new PublishedGameIndex(_file).Add(GameId, V1, Copy('a'));

            var again = new PublishedGameIndex(_file);

            PublishedGame published;
            Assert.IsTrue(again.TryGet(GameId, V1, out published));
            Assert.AreEqual(Copy('a').Fingerprint, published.Fingerprint);
            Assert.AreEqual(PublishedGameStatus.Known, published.Status);
            Assert.IsFalse(again.TryGet(GameId, V2, out published));
            Assert.AreEqual(1, again.Count);
        }

        [Test]
        public void TheFirstEntryOfAVersion_Stays()
        {
            var index = new PublishedGameIndex(_file);

            Assert.AreEqual(Copy('a').Fingerprint, index.Add(GameId, V1, Copy('a')).Fingerprint);
            Assert.AreEqual(Copy('a').Fingerprint, index.Add(GameId, V1, Copy('b')).Fingerprint);

            PublishedGame published;
            Assert.IsTrue(new PublishedGameIndex(_file).TryGet(GameId, V1, out published));
            Assert.AreEqual(Copy('a').Fingerprint, published.Fingerprint);
            Assert.AreEqual(1, File.ReadAllLines(_file).Length);
        }

        [Test]
        public void ShortAndLongFormOfAVersion_AreTheSameEntry()
        {
            var index = new PublishedGameIndex(_file);
            index.Add(GameId, new Version(1, 2), Copy('a'));

            PublishedGame published;
            Assert.IsTrue(index.TryGet(GameId, new Version(1, 2, 0, 0), out published));
        }

        [Test]
        public void OnlyAKnownCopy_IsKept()
        {
            var index = new PublishedGameIndex(_file);

            Assert.Throws<ArgumentException>(() => index.Add(GameId, V1, PublishedGame.None));
            Assert.Throws<ArgumentException>(() => index.Add(GameId, V1, PublishedGame.UnknownVersion));
            Assert.Throws<ArgumentException>(() => index.Add(GameId, V1, PublishedGame.Unavailable));
            Assert.AreEqual(0, index.Count);
        }

        [Test]
        public void LinesThatCannotBeRead_AreSkipped_AndReported()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            File.WriteAllLines(_file, new[] {
                "",
                "not an entry",
                GameId + " 1.0.0.0 " + Copy('a').Fingerprint,
                GameId + " 2.0.0.0 unknown",
                GameId + " x.y " + Copy('b').Fingerprint,
                "no-game 3.0.0.0 " + Copy('c').Fingerprint
            });
            var index = new PublishedGameIndex(_file);
            var problems = new List<string>();
            index.Problem += (message, exception) => problems.Add(message);

            Assert.AreEqual(1, index.Count);
            Assert.AreEqual(1, problems.Count);
            StringAssert.Contains("4 line(s)", problems[0]);

            PublishedGame published;
            Assert.IsTrue(index.TryGet(GameId, V1, out published));
        }

        [Test]
        public void AFileThatCannotBeWritten_IsReported_AndTheEntryIsKeptInMemory()
        {
            // A file where the folder of the index should be.
            var blocker = Path.Combine(_folder, "blocker");
            File.WriteAllText(blocker, "in the way");
            var index = new PublishedGameIndex(Path.Combine(blocker, "published-games.txt"));
            var problems = 0;
            index.Problem += (message, exception) => problems++;

            index.Add(GameId, V1, Copy('a'));

            PublishedGame published;
            Assert.IsTrue(index.TryGet(GameId, V1, out published));
            Assert.AreEqual(1, problems);
        }

        [Test]
        public void WithNoFile_TheIndexIsKeptInMemory()
        {
            var index = new PublishedGameIndex();
            index.Add(GameId, V1, Copy('a'));

            PublishedGame published;
            Assert.IsTrue(index.TryGet(GameId, V1, out published));
        }
    }
}
