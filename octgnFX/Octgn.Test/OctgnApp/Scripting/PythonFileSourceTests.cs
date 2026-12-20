using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using Octgn.Library.Verification;
using Octgn.Scripting;

namespace Octgn.Test.OctgnApp.Scripting
{
    [TestFixture, NonParallelizable]
    public class PythonFileSourceTests
    {
        private string _gameDirectory;

        [SetUp]
        public void SetUp() {
            GameSnapshot.Install(null);
            PythonFileSource.UseGameDirectory(null);
            PythonFileSource.ImportRefused = null;
            _gameDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "python-file-source-tests", Guid.NewGuid().ToString());
            Write("definition.xml", "<game/>");
            Write("Scripts/actions.py", "import helper\n");
            Write("Scripts/helper.py", "x = 1\n");
        }

        [TearDown]
        public void TearDown() {
            GameSnapshot.Install(null);
            PythonFileSource.UseGameDirectory(null);
            PythonFileSource.ImportRefused = null;
            try {
                Directory.Delete(_gameDirectory, true);
            } catch (IOException) {
            }
        }

        private string Write(string relativePath, string content) {
            var path = Path.Combine(_gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }

        private static string LibraryFile(string name) {
            return Path.Combine(PythonFileSource.LibraryDirectory, name);
        }

        [TestCase("abc.py")]
        [TestCase("bisect.py")]
        [TestCase("collections.py")]
        [TestCase("heapq.py")]
        [TestCase("keyword.py")]
        [TestCase("_abcoll.py")]
        public void LibraryModules_AreBuiltIn(string name) {
            Assert.AreEqual(PythonFileOrigin.BuiltIn, PythonFileSource.Locate(LibraryFile(name)));
            Assert.Greater(PythonFileSource.Read(LibraryFile(name)).Length, 0);
        }

        [Test]
        public void Read_GivesEachCallerItsOwnCopy() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var helper = Path.Combine(_gameDirectory, "Scripts", "helper.py");
            var builtIn = Encoding.ASCII.GetString(PythonFileSource.Read(LibraryFile("keyword.py")));

            foreach (var path in new[] { LibraryFile("keyword.py"), helper }) {
                var bytes = PythonFileSource.Read(path);
                for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)'#';
            }

            Assert.AreEqual(builtIn, Encoding.ASCII.GetString(PythonFileSource.Read(LibraryFile("keyword.py"))));
            Assert.AreEqual("x = 1\n", Encoding.ASCII.GetString(PythonFileSource.Read(helper)));
        }

        [Test]
        public void LibraryModules_MatchTheFilesTheyWereBuiltFrom() {
            // The build copies the library next to the tests. The built-in copy must be the same file.
            var onDisk = LibraryFile("collections.py");
            Assume.That(File.Exists(onDisk), "The library folder was not copied next to the tests.");

            CollectionAssert.AreEqual(File.ReadAllBytes(onDisk), PythonFileSource.Read(onDisk));
        }

        [Test]
        public void LibraryFolder_HasNoModulesBeyondTheBuiltInOnes() {
            Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(LibraryFile("dropped_in.py")));
            Assert.Throws<FileNotFoundException>(() => PythonFileSource.Read(LibraryFile("dropped_in.py")));
        }

        [Test]
        public void WithASnapshot_GameScriptsComeFromTheSnapshot() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var helper = Path.Combine(_gameDirectory, "Scripts", "helper.py");

            File.WriteAllText(helper, "x = 'tampered'\n");

            Assert.AreEqual(PythonFileOrigin.Snapshot, PythonFileSource.Locate(helper));
            Assert.AreEqual("x = 1\n", Encoding.ASCII.GetString(PythonFileSource.Read(helper)));
        }

        [Test]
        public void WithASnapshot_FoldersOfTheGameExist_WhateverIsOnDisk() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var scripts = Path.Combine(_gameDirectory, "Scripts");

            Directory.Delete(scripts, true);
            Directory.CreateDirectory(Path.Combine(_gameDirectory, "Added"));

            Assert.IsTrue(PythonFileSource.IsVerifiedFolder(_gameDirectory));
            Assert.IsTrue(PythonFileSource.IsVerifiedFolder(scripts));
            Assert.IsTrue(PythonFileSource.IsVerifiedFolder(scripts + Path.DirectorySeparatorChar));
            Assert.IsFalse(PythonFileSource.IsVerifiedFolder(Path.Combine(_gameDirectory, "Added")));
            Assert.IsFalse(PythonFileSource.IsVerifiedFolder(Path.GetDirectoryName(_gameDirectory)));
            Assert.IsFalse(PythonFileSource.IsVerifiedFolder(null));
        }

        [Test]
        public void TheLibraryFolder_AlwaysExists() {
            Assert.IsTrue(PythonFileSource.IsVerifiedFolder(PythonFileSource.LibraryDirectory));
            Assert.IsFalse(PythonFileSource.IsVerifiedFolder(_gameDirectory));
        }

        [Test]
        public void WithASnapshot_AnImportFindsWhatWasHashed_WhateverIsOnDisk() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var scripts = Path.Combine(_gameDirectory, "Scripts");
            Directory.Delete(scripts, true);
            Write("Scripts/late.py", "x = 1\n");

            string[] entries;
            // A hashed file is found, spelled as it was asked for.
            Assert.IsTrue(PythonFileSource.TryFindForImport(scripts, "Helper.py", true, false, out entries));
            CollectionAssert.AreEqual(new[] { Path.Combine(scripts, "Helper.py") }, entries);
            // A file added later is not.
            Assert.IsTrue(PythonFileSource.TryFindForImport(scripts, "late.py", true, false, out entries));
            Assert.IsEmpty(entries);
            // A folder that held hashed files is found.
            Assert.IsTrue(PythonFileSource.TryFindForImport(_gameDirectory, "Scripts", false, true, out entries));
            CollectionAssert.AreEqual(new[] { scripts }, entries);
            // The library has its built-in modules and no packages.
            Assert.IsTrue(PythonFileSource.TryFindForImport(PythonFileSource.LibraryDirectory, "collections.py", true, false, out entries));
            Assert.AreEqual(1, entries.Length);
            Assert.IsTrue(PythonFileSource.TryFindForImport(PythonFileSource.LibraryDirectory, "collections", false, true, out entries));
            Assert.IsEmpty(entries);
        }

        [Test]
        public void AnImport_LeavesOtherQuestionsToTheDisk() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var scripts = Path.Combine(_gameDirectory, "Scripts");

            string[] entries;
            // A script listing a folder.
            Assert.IsFalse(PythonFileSource.TryFindForImport(scripts, "*", true, true, out entries));
            Assert.IsFalse(PythonFileSource.TryFindForImport(scripts, "*.py", true, false, out entries));
            // A file that is not Python, and a folder with nothing hashed in it.
            Assert.IsFalse(PythonFileSource.TryFindForImport(scripts, "data.txt", true, false, out entries));
            Assert.IsFalse(PythonFileSource.TryFindForImport(_gameDirectory, "Decks", false, true, out entries));
            Assert.IsFalse(PythonFileSource.TryFindForImport(null, "helper.py", true, false, out entries));
        }

        [Test]
        public void WithNoSnapshot_AnImportLooksOnDisk_ExceptInTheLibrary() {
            var scripts = Path.Combine(_gameDirectory, "Scripts");

            string[] entries;
            Assert.IsFalse(PythonFileSource.TryFindForImport(scripts, "helper.py", true, false, out entries));
            Assert.IsFalse(PythonFileSource.TryFindForImport(_gameDirectory, "Scripts", false, true, out entries));
            Assert.IsFalse(PythonFileSource.TryFindForImport(PythonFileSource.LibraryDirectory, "collections", false, true, out entries));
            Assert.IsTrue(PythonFileSource.TryFindForImport(PythonFileSource.LibraryDirectory, "collections.py", true, false, out entries));
            Assert.AreEqual(1, entries.Length);
        }

        [Test]
        public void WithASnapshot_ScriptsAddedLaterDoNotExist() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            var late = Write("Scripts/late.py", "x = 1\n");

            Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(late));
            Assert.Throws<FileNotFoundException>(() => PythonFileSource.Read(late));
        }

        [Test]
        public void WithASnapshot_ScriptsOutsideTheGameDoNotExist() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            var outside = Path.Combine(TestContext.CurrentContext.WorkDirectory, "python-file-source-tests", "outside.py");
            File.WriteAllText(outside, "x = 1\n");
            try {
                Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(outside));
            } finally {
                File.Delete(outside);
            }
        }

        [Test]
        public void WithNoSnapshot_GameScriptsComeFromDisk() {
            var helper = Path.Combine(_gameDirectory, "Scripts", "helper.py");
            File.WriteAllText(helper, "x = 'edited by a game developer'\n");

            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(helper));
            Assert.AreEqual("x = 'edited by a game developer'\n", Encoding.ASCII.GetString(PythonFileSource.Read(helper)));

            // The library is built in all the same.
            Assert.AreEqual(PythonFileOrigin.BuiltIn, PythonFileSource.Locate(LibraryFile("collections.py")));
        }

        [TestCase("Scripts/actions.py")]
        [TestCase("/Scripts/actions.py")]
        public void GameScriptPath_IsThePathInsideTheGameFolder(string declaredPath) {
            var expected = Path.Combine(_gameDirectory, "Scripts", "actions.py");

            Assert.AreEqual(Path.GetFullPath(expected), Path.GetFullPath(PythonFileSource.GameScriptPath(_gameDirectory, declaredPath)));
        }

        [Test]
        public void GameScriptPath_OfAnUnusablePath_DoesNotThrow() {
            Assert.DoesNotThrow(() => PythonFileSource.GameScriptPath(_gameDirectory, "Scripts/act\0ions.py"));
            Assert.DoesNotThrow(() => PythonFileSource.GameScriptPath(_gameDirectory, null));
        }

        [Test]
        public void WithASnapshot_ADeclaredScriptRunsFromTheHashedCopy_AfterItWasDeleted() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            var script = PythonFileSource.GameScriptPath(_gameDirectory, "Scripts/actions.py");

            File.Delete(script);

            Assert.AreEqual("import helper\n", PythonFileSource.ReadGameScript(script));
        }

        // Published games declare paths that differ in case from their files, such as
        // scripts/attachCards.py for Scripts/attachcards.py.
        [TestCase("scripts/actions.py")]
        [TestCase("Scripts/Actions.py")]
        [TestCase("SCRIPTS\\ACTIONS.PY")]
        public void WithASnapshot_ADeclaredScriptIsFound_WhateverTheCaseOfItsPath(string declaredPath) {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Assert.IsTrue(DeclaredScript.IsAllowed(declaredPath));
            Assert.AreEqual("import helper\n", PythonFileSource.ReadGameScript(PythonFileSource.GameScriptPath(_gameDirectory, declaredPath)));
        }

        [TestCase("scripts/actions.py")]
        [TestCase("Scripts/Actions.py")]
        [TestCase("SCRIPTS\\ACTIONS.PY")]
        public void WithNoSnapshot_ADeclaredScriptIsFound_WhateverTheCaseOfItsPath(string declaredPath) {
            // As in developer mode, where the file is read from disk: true where OCTGN runs.
            Assume.That(Path.DirectorySeparatorChar == '\\', "File names ignore case on Windows only.");
            PythonFileSource.UseGameDirectory(_gameDirectory);

            Assert.IsTrue(DeclaredScript.IsAllowed(declaredPath));
            Assert.AreEqual("import helper\n", PythonFileSource.ReadGameScript(PythonFileSource.GameScriptPath(_gameDirectory, declaredPath)));
        }

        [Test]
        public void WithASnapshot_ADeclaredScriptThatIsNotAPythonFile_IsRefused() {
            Write("Scripts/actions.txt", "x = 'not hashed'\n");
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            var script = PythonFileSource.GameScriptPath(_gameDirectory, "Scripts/actions.txt");

            Assert.IsTrue(File.Exists(script));
            Assert.Throws<FileNotFoundException>(() => PythonFileSource.ReadGameScript(script));
        }

        [Test]
        public void WithASnapshot_ADeclaredScriptOutsideTheGameFolder_IsRefused() {
            var shared = Path.Combine(Path.GetDirectoryName(_gameDirectory), "shared-" + Path.GetFileName(_gameDirectory));
            Directory.CreateDirectory(shared);
            try {
                File.WriteAllText(Path.Combine(shared, "actions.py"), "x = 'not hashed'\n");
                GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

                var script = PythonFileSource.GameScriptPath(_gameDirectory, "../" + Path.GetFileName(shared) + "/actions.py");

                Assert.IsTrue(File.Exists(script));
                Assert.Throws<FileNotFoundException>(() => PythonFileSource.ReadGameScript(script));
            } finally {
                Directory.Delete(shared, true);
            }
        }

        [Test]
        public void WithNoSnapshot_ADeclaredScriptIsReadFromDisk() {
            Write("Scripts/actions.txt", "x = 'edited by a game developer'\n");

            var script = PythonFileSource.GameScriptPath(_gameDirectory, "Scripts/actions.txt");

            Assert.AreEqual("x = 'edited by a game developer'\n", PythonFileSource.ReadGameScript(script));
        }

        [Test]
        public void WithAGameDirectoryAndNoSnapshot_OnlyTheGamesPythonFilesAreThere() {
            PythonFileSource.UseGameDirectory(_gameDirectory);
            var outside = Path.Combine(Path.GetDirectoryName(_gameDirectory), "elsewhere-" + Path.GetFileName(_gameDirectory), "shared.py");
            var sameStart = _gameDirectory + "-other" + Path.DirectorySeparatorChar + "shared.py";

            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(_gameDirectory, "Scripts", "helper.py")));
            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(_gameDirectory, "Scripts", "not-there-yet.py")));
            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(_gameDirectory.ToUpperInvariant(), "lib", "extra.py")));
            Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(outside));
            Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(sameStart));
            Assert.AreEqual(PythonFileOrigin.Missing, PythonFileSource.Locate(Path.Combine(_gameDirectory, "..", "shared.py")));
            Assert.AreEqual(PythonFileOrigin.BuiltIn, PythonFileSource.Locate(LibraryFile("collections.py")));
            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(Path.GetDirectoryName(_gameDirectory), "data.json")));
            Assert.Throws<FileNotFoundException>(() => PythonFileSource.Read(outside));
        }

        [Test]
        public void ARefusedImport_IsReportedOnce_AndOnlyForAFileThatIsThere() {
            var outsideFolder = _gameDirectory + "-outside";
            Directory.CreateDirectory(outsideFolder);
            try {
                var there = Path.Combine(outsideFolder, "shared.py");
                File.WriteAllText(there, "x = 1\n");
                var refused = new System.Collections.Generic.List<string>();
                PythonFileSource.ImportRefused = refused.Add;
                PythonFileSource.UseGameDirectory(_gameDirectory);

                PythonFileSource.Locate(there);
                PythonFileSource.Locate(there);
                PythonFileSource.Locate(Path.Combine(outsideFolder, "never-existed.py"));

                CollectionAssert.AreEqual(new[] { there }, refused);
            } finally {
                Directory.Delete(outsideFolder, true);
            }
        }

        [Test]
        public void FilesThatAreNotPython_AreLeftAlone() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(_gameDirectory, "data.json")));
            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(Path.Combine(_gameDirectory, "definition.xml")));
            Assert.AreEqual(PythonFileOrigin.Disk, PythonFileSource.Locate(null));
        }
    }
}
