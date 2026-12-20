using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class GameManifestTests
    {
        // SHA-256 of the file contents in FixedFiles, worked out outside OCTGN.
        private const string DefinitionHash = "f6eee2a9f6c170b39137461364df6aa730baaef42cf31d421f19fed508a97fd7";
        private const string ActionsHash = "0c2863d70c1f0e4d3682a1608c1e161ec2fad5bc4d911fc69e314677ca080149";
        private const string HelperHash = "eccc39336aa8fb60a3dd2e3eb2c56a0f2759b67df27ac8a27a48f22dd691fb34";
        private const string SetHash = "f1b94829d4bcb5ca978f78d8b9e17ee161b39efade0eb8b94c8e297325bb194c";

        // SHA-256 of the manifest text of FixedFiles, worked out outside OCTGN. If this test
        // fails, the manifest format changed, and every published game hash changed with it.
        private const string FixedGameHash = "35bcf24a3cecac388b45546f73df8af7eb7c19550f784ae06cf49e6559035414";

        internal static readonly Dictionary<string, string> FixedFiles = new Dictionary<string, string> {
            { "definition.xml", "<game/>" },
            { "scripts/actions.py", "def a():\n    return 1\n" },
            { "scripts/helper.py", "x = 1\r\n" },
            { "sets/abc/set.xml", "<set/>" },
        };

        private static GameManifest FixedManifest() {
            return GameManifest.Create(new[] {
                // Deliberately out of order.
                new KeyValuePair<string, string>("sets/abc/set.xml", SetHash),
                new KeyValuePair<string, string>("scripts/helper.py", HelperHash),
                new KeyValuePair<string, string>("definition.xml", DefinitionHash),
                new KeyValuePair<string, string>("scripts/actions.py", ActionsHash),
            });
        }

        [Test]
        public void Hash_OfFixedFiles_IsTheKnownValue() {
            var manifest = FixedManifest();

            Assert.AreEqual(
                DefinitionHash + "  definition.xml\n"
                + ActionsHash + "  scripts/actions.py\n"
                + HelperHash + "  scripts/helper.py\n"
                + SetHash + "  sets/abc/set.xml\n",
                manifest.Text);
            Assert.AreEqual(FixedGameHash, manifest.Hash);
        }

        [Test]
        public void HashBytes_OfFixedFiles_AreTheKnownValues() {
            Assert.AreEqual(DefinitionHash, GameManifest.HashBytes(System.Text.Encoding.ASCII.GetBytes(FixedFiles["definition.xml"])));
            Assert.AreEqual(HelperHash, GameManifest.HashBytes(System.Text.Encoding.ASCII.GetBytes(FixedFiles["scripts/helper.py"])));
            Assert.AreEqual(
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                GameManifest.HashStream(new MemoryStream(new byte[0])));
        }

        [Test]
        public void Hash_ChangesWhenOneFileChanges() {
            var changed = GameManifest.Create(new[] {
                new KeyValuePair<string, string>("definition.xml", DefinitionHash),
                new KeyValuePair<string, string>("scripts/actions.py", HelperHash),
                new KeyValuePair<string, string>("scripts/helper.py", HelperHash),
                new KeyValuePair<string, string>("sets/abc/set.xml", SetHash),
            });

            Assert.AreNotEqual(FixedGameHash, changed.Hash);
            CollectionAssert.AreEqual(new[] { "scripts/actions.py" }, FixedManifest().Differences(changed).ToArray());
        }

        [Test]
        public void Hash_ChangesWhenAFileIsAdded() {
            var added = GameManifest.Create(FixedManifest().Files.Concat(new[] {
                new KeyValuePair<string, string>("cheat.py", HelperHash),
            }));

            Assert.AreNotEqual(FixedGameHash, added.Hash);
            CollectionAssert.AreEqual(new[] { "cheat.py" }, FixedManifest().Differences(added).ToArray());
            CollectionAssert.AreEqual(new[] { "cheat.py" }, added.Differences(FixedManifest()).ToArray());
        }

        [Test]
        public void Create_RefusesTheSamePathTwice() {
            Assert.Throws<InvalidDataException>(() => GameManifest.Create(new[] {
                new KeyValuePair<string, string>("scripts/actions.py", ActionsHash),
                new KeyValuePair<string, string>("scripts/actions.py", HelperHash),
            }));
        }

        [Test]
        public void Create_RefusesPathsAndHashesThatAreNotCanonical() {
            Assert.Throws<ArgumentException>(() => GameManifest.Create(new[] {
                new KeyValuePair<string, string>("Scripts\\Actions.py", ActionsHash),
            }));
            Assert.Throws<ArgumentException>(() => GameManifest.Create(new[] {
                new KeyValuePair<string, string>("scripts/actions.py", ActionsHash.ToUpperInvariant()),
            }));
            Assert.Throws<ArgumentException>(() => GameManifest.Create(new[] {
                new KeyValuePair<string, string>("readme.txt", ActionsHash),
            }));
        }

        [TestCase("Scripts\\Actions.PY", "scripts/actions.py")]
        [TestCase("Sets/ABC/set.xml", "sets/abc/set.xml")]
        [TestCase("\\definition.xml", "definition.xml")]
        public void CanonicalPath_UsesForwardSlashesAndLowercase(string relativePath, string expected) {
            Assert.AreEqual(expected, GameManifest.CanonicalPath(relativePath));
        }

        [TestCase("definition.xml", true)]
        [TestCase("scripts/actions.py", true)]
        [TestCase("anything/deep/inside/module.py", true)]
        [TestCase("sets/abc/set.xml", true)]
        [TestCase("sets/abc/cards/extra.xml", true)]
        [TestCase("sets/abc/cards/picture.png", false)]
        [TestCase("other.xml", false)]
        [TestCase("proxy/proxydef.xml", false)]
        [TestCase("scripts/definition.xml", false)]
        [TestCase("scripts/actions.pyc", false)]
        [TestCase("decks/starter.o8d", false)]
        [TestCase("Scripts/Actions.py", false, Description = "Not canonical")]
        [TestCase("", false)]
        public void IsCovered_CoversTheDefinitionPythonAndSetXml(string canonicalPath, bool expected) {
            Assert.AreEqual(expected, GameManifest.IsCovered(canonicalPath));
        }

        [TestCase("sets/abc/set.xml", true)]
        [TestCase("sets/abc/cards/extra.xml", true)]
        [TestCase("definition.xml", false)]
        [TestCase("scripts/actions.py", false)]
        [TestCase("sets/abc/extra.py", false, Description = "A script is a script wherever it is")]
        [TestCase("readme.txt", false, Description = "Not covered at all")]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsCardData_IsTheXmlUnderSets(string canonicalPath, bool expected) {
            Assert.AreEqual(expected, GameManifest.IsCardData(canonicalPath));
        }
    }
}
