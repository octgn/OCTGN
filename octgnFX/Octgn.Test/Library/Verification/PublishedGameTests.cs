using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class PublishedGameTests
    {
        private static readonly string HashA = new string('a', 64);

        private static KeyValuePair<string, Func<Stream>> PackageFile(string path, string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            return new KeyValuePair<string, Func<Stream>>(path, () => new MemoryStream(bytes));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void TryParseArgument_Nothing_IsNone(string value)
        {
            PublishedGame published;

            Assert.IsTrue(PublishedGame.TryParseArgument(value, out published));
            Assert.AreSame(PublishedGame.None, published);
            Assert.AreEqual(PublishedGameStatus.None, published.Status);
            Assert.AreEqual(string.Empty, published.Fingerprint);
        }

        [Test]
        public void TryParseArgument_Unknown_IsUnknownVersion()
        {
            PublishedGame published;

            Assert.IsTrue(PublishedGame.TryParseArgument("unknown", out published));
            Assert.AreEqual(PublishedGameStatus.UnknownVersion, published.Status);
            Assert.AreEqual(string.Empty, published.Fingerprint);
        }

        [Test]
        public void TryParseArgument_Fingerprint_IsKnown()
        {
            PublishedGame published;

            Assert.IsTrue(PublishedGame.TryParseArgument("1:" + HashA, out published));
            Assert.AreEqual(PublishedGameStatus.Known, published.Status);
            Assert.AreEqual("1:" + HashA, published.Fingerprint);
        }

        [TestCase("garbage")]
        [TestCase("1:")]
        [TestCase(":aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [TestCase("1:abc")]
        [TestCase("1:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [TestCase("UNKNOWN")]
        public void TryParseArgument_Unreadable_IsRefusedAndLeavesNone(string value)
        {
            PublishedGame published;

            Assert.IsFalse(PublishedGame.TryParseArgument(value, out published));
            Assert.AreSame(PublishedGame.None, published);
        }

        [Test]
        public void ToArgument_ReadsBackTheSame()
        {
            var manifest = GameManifest.Create(new[] { new KeyValuePair<string, string>("definition.xml", HashA) });
            var known = PublishedGame.Known(manifest);

            Assert.IsNull(PublishedGame.None.ToArgument(), "Nothing known means no argument at all");
            Assert.AreEqual("unknown", PublishedGame.UnknownVersion.ToArgument());
            Assert.AreEqual(GameManifest.CurrentFormat + ":" + manifest.Hash, known.ToArgument());

            PublishedGame back;
            Assert.IsTrue(PublishedGame.TryParseArgument(known.ToArgument(), out back));
            Assert.AreEqual(PublishedGameStatus.Known, back.Status);
            Assert.AreEqual(known.Fingerprint, back.Fingerprint);

            Assert.IsTrue(PublishedGame.TryParseArgument(PublishedGame.UnknownVersion.ToArgument(), out back));
            Assert.AreEqual(PublishedGameStatus.UnknownVersion, back.Status);
        }

        [Test]
        public void Known_FingerprintIsWhatAClientWithTheSameFilesReports()
        {
            var manifest = GameManifest.Create(new[] { new KeyValuePair<string, string>("definition.xml", HashA) });

            ClientFingerprint client;
            Assert.IsTrue(ClientFingerprint.TryCreate(GameManifest.CurrentFormat, manifest.Hash, false, out client));

            Assert.IsTrue(ClientFingerprint.Matches(PublishedGame.Known(manifest).Fingerprint, client.Value));
        }

        [Test]
        public void HashPackage_GivesTheHashOfTheInstalledGame()
        {
            // What the package holds, with the paths a package uses...
            var package = new[]
            {
                PackageFile("_rels\\.rels", "packaging"),
                PackageFile("844d5fe3-bdb5-4ad2-ba83-88c2c2db6d88.nuspec", "packaging"),
                PackageFile("def\\definition.xml", "the game"),
                PackageFile("def\\Scripts\\actions.py", "def act(): pass"),
                PackageFile("def\\Scripts\\Lib\\Helpers.PY", "x = 1"),
                PackageFile("def\\Sets\\Base Set\\set.xml", "cards"),
                PackageFile("def\\Sets\\Base Set\\Decks\\starter.o8d", "a deck"),
                PackageFile("def\\Resources\\board.png", "a picture"),
                PackageFile("def\\Documents\\rules.xml", "not card data"),
                PackageFile("tools\\install.py", "not part of the game"),
            };

            // ...and the game folder a client ends up with after installing it.
            var folder = Path.Combine(Path.GetTempPath(), "octgn-published-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var file in package)
                {
                    if (!file.Key.StartsWith("def\\")) continue;

                    var target = Path.Combine(folder, file.Key.Substring(4).Replace('\\', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var from = file.Value())
                    using (var to = File.Create(target))
                    {
                        from.CopyTo(to);
                    }
                }

                var installed = GameSnapshot.Capture(folder).Manifest;
                var published = PublishedGame.HashPackage(package);

                Assert.AreEqual(4, published.Count, "definition.xml, two scripts and one set");
                Assert.AreEqual(installed.Text, published.Text);
                Assert.AreEqual(installed.Hash, published.Hash);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void HashPackage_ChangedScript_ChangesTheHash()
        {
            var original = PublishedGame.HashPackage(new[]
            {
                PackageFile("def/definition.xml", "the game"),
                PackageFile("def/scripts/actions.py", "def act(): pass"),
            });
            var changed = PublishedGame.HashPackage(new[]
            {
                PackageFile("def/definition.xml", "the game"),
                PackageFile("def/scripts/actions.py", "def act(): cheat()"),
            });

            Assert.AreNotEqual(original.Hash, changed.Hash);
        }

        [Test]
        public void HashPackage_WithoutAGameDefinition_IsAnError()
        {
            Assert.Throws<InvalidDataException>(() => PublishedGame.HashPackage(new[]
            {
                PackageFile("def/scripts/actions.py", "def act(): pass"),
                PackageFile("definition.xml", "outside def, so not installed"),
            }));
        }

        [Test]
        public void HashPackage_SameFileTwice_IsAnError()
        {
            Assert.Throws<InvalidDataException>(() => PublishedGame.HashPackage(new[]
            {
                PackageFile("def/definition.xml", "the game"),
                PackageFile("def/Scripts/a.py", "one"),
                PackageFile("def/scripts/A.py", "two"),
            }));
        }
    }
}
