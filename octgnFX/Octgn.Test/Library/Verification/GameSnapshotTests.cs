using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture, NonParallelizable]
    public class GameSnapshotTests
    {
        private const string FixedGameHash = "35bcf24a3cecac388b45546f73df8af7eb7c19550f784ae06cf49e6559035414";

        private string _gameDirectory;

        [SetUp]
        public void SetUp() {
            GameSnapshot.Install(null);
            _gameDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "game-snapshot-tests", Guid.NewGuid().ToString());
            WriteFixedGame(_gameDirectory);
        }

        [TearDown]
        public void TearDown() {
            GameSnapshot.Install(null);
            try {
                Directory.Delete(_gameDirectory, true);
            } catch (IOException) {
            }
        }

        /// <summary>
        /// Writes the files of <see cref="GameManifestTests.FixedFiles"/> with mixed-case names,
        /// next to files the game hash does not cover.
        /// </summary>
        internal static void WriteFixedGame(string gameDirectory) {
            Write(gameDirectory, "definition.xml", "<game/>");
            Write(gameDirectory, "Scripts/actions.py", "def a():\n    return 1\n");
            Write(gameDirectory, "Scripts/Helper.PY", "x = 1\r\n");
            Write(gameDirectory, "Sets/ABC/set.xml", "<set/>");

            Write(gameDirectory, "Sets/ABC/Cards/picture.png", "not hashed");
            Write(gameDirectory, "Decks/starter.o8d", "not hashed");
            Write(gameDirectory, "readme.txt", "not hashed");
        }

        private static string Write(string gameDirectory, string relativePath, string content) {
            var path = Path.Combine(gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes(content));
            return path;
        }

        private string PathOf(string relativePath) {
            return Path.Combine(_gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        [Test]
        public void Capture_OfFixedGame_GivesTheKnownHash() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            Assert.AreEqual(FixedGameHash, snapshot.Hash);
            CollectionAssert.AreEqual(
                new[] { "definition.xml", "scripts/actions.py", "scripts/helper.py", "sets/abc/set.xml" },
                snapshot.Manifest.Files.Select(x => x.Key).ToArray());
        }

        [Test]
        public void Capture_OfTwoCopiesOfAGame_GivesTheSameHash() {
            var copy = _gameDirectory + "-copy";
            try {
                WriteFixedGame(copy);

                Assert.AreEqual(GameSnapshot.Capture(_gameDirectory).Hash, GameSnapshot.Capture(copy + Path.DirectorySeparatorChar).Hash);
            } finally {
                Directory.Delete(copy, true);
            }
        }

        [Test]
        public void Capture_SeesAnEditedScript() {
            var original = GameSnapshot.Capture(_gameDirectory);

            File.AppendAllText(PathOf("Scripts/actions.py"), "def peek(): return 'opponent hand'\n");
            var edited = GameSnapshot.Capture(_gameDirectory);

            Assert.AreNotEqual(original.Hash, edited.Hash);
            CollectionAssert.AreEqual(new[] { "scripts/actions.py" }, original.Manifest.Differences(edited.Manifest).ToArray());
        }

        [Test]
        public void Capture_SeesAnAddedPythonFileAnywhere() {
            var original = GameSnapshot.Capture(_gameDirectory);

            Write(_gameDirectory, "site.py", "print 'hello'\n");
            Write(_gameDirectory, "Decks/sneaky.py", "x = 1\n");
            var edited = GameSnapshot.Capture(_gameDirectory);

            CollectionAssert.AreEqual(new[] { "decks/sneaky.py", "site.py" }, original.Manifest.Differences(edited.Manifest).ToArray());
        }

        [Test]
        public void Capture_SeesEditedCardData() {
            var original = GameSnapshot.Capture(_gameDirectory);

            File.WriteAllText(PathOf("Sets/ABC/set.xml"), "<set cheat='true'/>");
            var edited = GameSnapshot.Capture(_gameDirectory);

            CollectionAssert.AreEqual(new[] { "sets/abc/set.xml" }, original.Manifest.Differences(edited.Manifest).ToArray());
        }

        [Test]
        public void Capture_IgnoresFilesTheHashDoesNotCover() {
            var original = GameSnapshot.Capture(_gameDirectory);

            File.WriteAllText(PathOf("readme.txt"), "changed");
            File.WriteAllText(PathOf("Sets/ABC/Cards/picture.png"), "changed");
            Write(_gameDirectory, "Decks/another.o8d", "new");

            Assert.AreEqual(original.Hash, GameSnapshot.Capture(_gameDirectory).Hash);
        }

        [Test]
        public void Capture_OfAMissingFolder_Throws() {
            Assert.Throws<DirectoryNotFoundException>(() => GameSnapshot.Capture(_gameDirectory + "-missing"));
        }

        [Test]
        public void Read_GivesTheHashedScript_AfterTheFileChanged() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.WriteAllText(PathOf("Scripts/actions.py"), "def a():\n    return 'tampered'\n");

            Assert.AreEqual("def a():\n    return 1\n", GameSnapshot.ReadAllText(PathOf("Scripts/actions.py")));
            Assert.AreEqual("def a():\n    return 1\n", Encoding.ASCII.GetString(GameSnapshot.ReadAllBytes(PathOf("Scripts/actions.py"))));
            using (var reader = new StreamReader(GameSnapshot.OpenRead(PathOf("Scripts/actions.py")))) {
                Assert.AreEqual("def a():\n    return 1\n", reader.ReadToEnd());
            }
        }

        [Test]
        public void Read_GivesTheHashedScript_AfterTheFileWasDeleted() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.Delete(PathOf("definition.xml"));

            Assert.AreEqual("<game/>", GameSnapshot.ReadAllText(PathOf("definition.xml")));
        }

        [Test]
        public void Read_GivesTheHashedScript_WhenTheScriptIsUnderSets() {
            var script = Write(_gameDirectory, "Sets/ABC/extra.py", "y = 2\n");
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.WriteAllText(script, "y = 'tampered'\n");
            Assert.AreEqual("y = 2\n", GameSnapshot.ReadAllText(script));

            File.Delete(script);
            Assert.AreEqual("y = 2\n", GameSnapshot.ReadAllText(script));
        }

        [Test]
        public void ReadText_GivesTheHashedText_AfterTheFileChangedOrWasDeleted() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            File.WriteAllText(PathOf("Scripts/actions.py"), "def a():\n    return 'tampered'\n");
            Assert.AreEqual("def a():\n    return 1\n", snapshot.ReadText(PathOf("Scripts/actions.py")));

            File.Delete(PathOf("Scripts/actions.py"));
            Assert.AreEqual("def a():\n    return 1\n", snapshot.ReadText(PathOf("Scripts/actions.py")));
        }

        [Test]
        public void ReadText_RefusesAFileTheHashDoesNotCover() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            // It is there, and ReadAllText would read it from disk.
            Assert.IsTrue(File.Exists(PathOf("readme.txt")));
            Assert.Throws<FileNotFoundException>(() => snapshot.ReadText(PathOf("readme.txt")));
        }

        [Test]
        public void ReadText_RefusesAFileOutsideTheGameFolder() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            var otherGame = _gameDirectory + "-other";
            try {
                Write(otherGame, "Scripts/actions.py", "other game");
                var throughTheGameFolder = Path.Combine(_gameDirectory, "..", Path.GetFileName(otherGame), "Scripts", "actions.py");

                Assert.IsTrue(File.Exists(throughTheGameFolder));
                Assert.Throws<FileNotFoundException>(() => snapshot.ReadText(throughTheGameFolder));
            } finally {
                Directory.Delete(otherGame, true);
            }
        }

        [Test]
        public void ReadText_RefusesAFileAddedAfterTheSnapshot() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            var late = Write(_gameDirectory, "Scripts/late.py", "x = 1\n");

            Assert.Throws<FileNotFoundException>(() => snapshot.ReadText(late));
        }

        [Test]
        public void Read_GivesEachCallerItsOwnCopy() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            GameSnapshot.Install(snapshot);

            var first = snapshot.Read(PathOf("Scripts/actions.py"));
            for (var i = 0; i < first.Length; i++) first[i] = (byte)'#';
            var viaStatic = GameSnapshot.ReadAllBytes(PathOf("definition.xml"));
            for (var i = 0; i < viaStatic.Length; i++) viaStatic[i] = (byte)'#';

            Assert.AreEqual("def a():\n    return 1\n", Encoding.ASCII.GetString(snapshot.Read(PathOf("Scripts/actions.py"))));
            Assert.AreEqual("def a():\n    return 1\n", snapshot.ReadText(PathOf("Scripts/actions.py")));
            Assert.AreEqual("<game/>", GameSnapshot.ReadAllText(PathOf("definition.xml")));
        }

        [Test]
        public void OpenRead_GivesAStreamThatCannotChangeTheSnapshot() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            using (var stream = GameSnapshot.OpenRead(PathOf("Scripts/actions.py"))) {
                Assert.IsFalse(stream.CanWrite);
                Assert.Throws<UnauthorizedAccessException>(() => ((MemoryStream)stream).GetBuffer());
            }
        }

        [Test]
        public void Files_ListsWhatWasThereWhenTheSnapshotWasTaken() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            File.Delete(PathOf("Sets/ABC/set.xml"));
            Write(_gameDirectory, "Scripts/late.py", "x = 1\n");

            var files = snapshot.Files.ToArray();

            Assert.AreEqual(4, files.Length);
            foreach (var file in files) {
                Assert.IsTrue(snapshot.Contains(file), file);
            }
            Assert.IsTrue(files.Any(x => x.EndsWith(Path.Combine("sets", "abc", "set.xml"), StringComparison.Ordinal)));
        }

        [Test]
        public void ContainsFolder_IsTrueForFoldersThatHeldHashedFiles() {
            Write(_gameDirectory, "Scripts/pkg/deep/inner.py", "x = 1");
            Directory.CreateDirectory(PathOf("Decks"));
            var snapshot = GameSnapshot.Capture(_gameDirectory);

            Directory.Delete(PathOf("Scripts"), true);
            Directory.CreateDirectory(PathOf("Added"));

            Assert.IsTrue(snapshot.ContainsFolder(_gameDirectory));
            Assert.IsTrue(snapshot.ContainsFolder(PathOf("Scripts")));
            Assert.IsTrue(snapshot.ContainsFolder(PathOf("SCRIPTS/pkg")));
            Assert.IsTrue(snapshot.ContainsFolder(PathOf("Scripts/pkg/deep") + Path.DirectorySeparatorChar));
            Assert.IsFalse(snapshot.ContainsFolder(PathOf("Scripts/pkg/deep/inner.py")));
            Assert.IsFalse(snapshot.ContainsFolder(PathOf("Scripts/pk")));
            Assert.IsFalse(snapshot.ContainsFolder(PathOf("Decks")));
            Assert.IsFalse(snapshot.ContainsFolder(PathOf("Added")));
            Assert.IsFalse(snapshot.ContainsFolder(_gameDirectory + "-other"));
            Assert.IsFalse(snapshot.ContainsFolder(Path.GetDirectoryName(_gameDirectory)));
            Assert.IsFalse(snapshot.ContainsFolder(null));
        }

        [Test]
        public void Read_FindsTheFile_HoweverThePathIsWritten() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            File.WriteAllText(PathOf("Scripts/actions.py"), "tampered");

            var withDots = Path.Combine(_gameDirectory, "Sets", "..", "Scripts", "actions.py");
            var otherCase = PathOf("Scripts/actions.py").ToUpperInvariant();

            Assert.AreEqual("def a():\n    return 1\n", GameSnapshot.ReadAllText(withDots));
            Assert.IsTrue(GameSnapshot.Current.Contains(otherCase));
        }

        [Test]
        public void Read_GivesTheHashedCardData_AfterTheFileChanged() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.WriteAllText(PathOf("Sets/ABC/set.xml"), "<set cheat='true'/>");

            Assert.AreEqual("<set/>", GameSnapshot.ReadAllText(PathOf("Sets/ABC/set.xml")));
            using (var reader = new StreamReader(GameSnapshot.OpenRead(PathOf("Sets/ABC/set.xml")))) {
                Assert.AreEqual("<set/>", reader.ReadToEnd());
            }
        }

        [Test]
        public void Read_GivesTheHashedCardData_AfterTheFileWasRemoved() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Directory.Delete(PathOf("Sets"), true);

            Assert.AreEqual("<set/>", Encoding.ASCII.GetString(GameSnapshot.ReadAllBytes(PathOf("Sets/ABC/set.xml"))));
        }

        [Test]
        public void Capture_ReadsEachFileOnce_SoWhatIsLoadedIsWhatWasHashed() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            var hash = snapshot.Hash;

            // Everything the hash covers is gone before the first file is loaded.
            Directory.Delete(_gameDirectory, true);
            GameSnapshot.Install(snapshot);

            Assert.AreEqual("<game/>", GameSnapshot.ReadAllText(PathOf("definition.xml")));
            Assert.AreEqual("def a():\n    return 1\n", GameSnapshot.ReadAllText(PathOf("Scripts/actions.py")));
            Assert.AreEqual("<set/>", GameSnapshot.ReadAllText(PathOf("Sets/ABC/set.xml")));
            Assert.AreEqual(hash, GameSnapshot.Current.Hash);
        }

        [Test]
        public void ReleaseCardData_KeepsTheScriptsAndTheDefinition() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            GameSnapshot.Install(snapshot);

            snapshot.ReleaseCardData();
            snapshot.ReleaseCardData();
            Directory.Delete(_gameDirectory, true);

            Assert.AreEqual("<game/>", GameSnapshot.ReadAllText(PathOf("definition.xml")));
            Assert.AreEqual("def a():\n    return 1\n", GameSnapshot.ReadAllText(PathOf("Scripts/actions.py")));
            Assert.IsTrue(snapshot.Contains(PathOf("Sets/ABC/set.xml")));
        }

        [Test]
        public void ReleaseCardData_KeepsAScriptThatIsUnderSets() {
            var script = Write(_gameDirectory, "Sets/ABC/extra.py", "y = 2\n");
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            GameSnapshot.Install(snapshot);

            snapshot.ReleaseCardData();
            File.Delete(script);

            Assert.AreEqual("y = 2\n", GameSnapshot.ReadAllText(script));
        }

        [Test]
        public void AfterReleaseCardData_CardDataIsReadAgain_AndHasToBeWhatWasHashed() {
            var snapshot = GameSnapshot.Capture(_gameDirectory);
            GameSnapshot.Install(snapshot);
            snapshot.ReleaseCardData();

            Assert.AreEqual("<set/>", GameSnapshot.ReadAllText(PathOf("Sets/ABC/set.xml")));

            File.WriteAllText(PathOf("Sets/ABC/set.xml"), "<set cheat='true'/>");

            Assert.Throws<InvalidDataException>(() => GameSnapshot.ReadAllText(PathOf("Sets/ABC/set.xml")));
            Assert.Throws<InvalidDataException>(() => GameSnapshot.OpenRead(PathOf("Sets/ABC/set.xml")));

            File.Delete(PathOf("Sets/ABC/set.xml"));

            Assert.Throws<InvalidDataException>(() => GameSnapshot.ReadAllBytes(PathOf("Sets/ABC/set.xml")));
        }

        [Test]
        public void Read_RefusesFilesAddedAfterTheSnapshot() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            var script = Write(_gameDirectory, "Scripts/late.py", "x = 1\n");
            var set = Write(_gameDirectory, "Sets/NEW/set.xml", "<set/>");

            Assert.IsTrue(GameSnapshot.Current.Covers(script));
            Assert.IsFalse(GameSnapshot.Current.Contains(script));
            Assert.Throws<FileNotFoundException>(() => GameSnapshot.ReadAllText(script));
            Assert.Throws<FileNotFoundException>(() => GameSnapshot.OpenRead(set));
        }

        [Test]
        public void Read_LeavesOtherFilesAlone() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            // In the game folder, but not covered by the hash.
            File.WriteAllText(PathOf("readme.txt"), "changed");
            Assert.AreEqual("changed", GameSnapshot.ReadAllText(PathOf("readme.txt")));
            Assert.IsFalse(GameSnapshot.Current.Covers(PathOf("readme.txt")));

            // Covered kind of file, but in another game's folder.
            var otherGame = _gameDirectory + "-other";
            try {
                var otherScript = Write(otherGame, "Scripts/actions.py", "other game");
                Assert.IsFalse(GameSnapshot.Current.Covers(otherScript));
                Assert.AreEqual("other game", GameSnapshot.ReadAllText(otherScript));
            } finally {
                Directory.Delete(otherGame, true);
            }
        }

        [Test]
        public void Read_WithNoSnapshotInstalled_ReadsTheFileAsItIs() {
            File.WriteAllText(PathOf("Scripts/actions.py"), "edited by a game developer");

            Assert.IsNull(GameSnapshot.Current);
            Assert.AreEqual("edited by a game developer", GameSnapshot.ReadAllText(PathOf("Scripts/actions.py")));
        }
    }
}
