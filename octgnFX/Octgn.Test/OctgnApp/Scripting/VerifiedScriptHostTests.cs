using System;
using System.IO;
using System.Text;
using IronPython.Hosting;
using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;
using NUnit.Framework;
using Octgn.Library.Verification;
using Octgn.Scripting;

namespace Octgn.Test.OctgnApp.Scripting
{
    /// <summary>
    /// Runs real Python through <see cref="VerifiedScriptHost"/>, the way the game engine sets it up.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class VerifiedScriptHostTests
    {
        private string _gameDirectory;

        [SetUp]
        public void SetUp() {
            GameSnapshot.Install(null);
            PythonFileSource.UseGameDirectory(null);
            PythonFileSource.ImportRefused = null;
            _gameDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "verified-script-host-tests", Guid.NewGuid().ToString());
            Write("definition.xml", "<game/>");
            Write("Scripts/actions.py", "import helper\ndef draw(): return helper.value()\n");
            Write("Scripts/helper.py", "def value(): return 'ORIGINAL'\n");
            Write("Scripts/pkg/__init__.py", "name = 'pkg'\n");
            Write("Scripts/pkg/inner.py", "v = 7\n");
            Write("Scripts/data.txt", "data file");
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
            try {
                Directory.Delete(OutsideFolder, true);
            } catch (IOException) {
            }
        }

        /// <summary>
        /// A folder next to the game's folder, for Python files that are not the game's.
        /// </summary>
        private string OutsideFolder => _gameDirectory + "-outside";

        private string WriteOutside(string name, string content) {
            Directory.CreateDirectory(OutsideFolder);
            var path = Path.Combine(OutsideFolder, name);
            File.WriteAllText(path, content);
            return path;
        }

        // A zip archive that holds one module, zmod.py, with the line: v = 'FROM A ZIP'
        private const string ZipWithOneModule =
            "UEsDBBQAAAAAAAAAIVAgd8VPEQAAABEAAAAHAAAAem1vZC5weXYgPSAnRlJPTSBBIFpJUCcKUEsBAhQDFAAAAAAAAAAhUCB3xU8RAAAAEQAAAAcAAAAAAAAAAAAAAIABAAAAAHptb2QucHlQSwUGAAAAAAEAAQA1AAAANgAAAAAA";

        private static string AddToImportPath(string folder) {
            return "import sys\nsys.path.append(r'" + folder + "')\n";
        }

        private string Write(string relativePath, string content) {
            var path = PathOf(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }

        private string PathOf(string relativePath) {
            return Path.Combine(_gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        private ScriptEngine CreateEngine() {
            var engine = VerifiedScriptHost.CreateEngine();
            engine.SetSearchPaths(new[] { PythonFileSource.LibraryDirectory, _gameDirectory, PathOf("Scripts") });
            return engine;
        }

        /// <summary>
        /// Loads the game's main script the way the engine does, runs <paramref name="code"/>
        /// after it, and returns what was printed, or the error.
        /// </summary>
        private string Run(string code) {
            var engine = CreateEngine();
            var output = new MemoryStream();
            var writer = new StreamWriter(output) { AutoFlush = true };
            engine.Runtime.IO.SetOutput(output, writer);
            var scope = engine.CreateScope();
            try {
                var mainScript = PathOf("Scripts/actions.py");
                engine.CreateScriptSourceFromString(GameSnapshot.ReadAllText(mainScript), mainScript).Execute(scope);
                engine.CreateScriptSourceFromString(code, SourceCodeKind.Statements).Execute(scope);
            } catch (Exception e) {
                writer.Write("ERROR " + e.GetType().Name + ": " + e.Message);
            }
            return Encoding.UTF8.GetString(output.ToArray()).Trim();
        }

        [Test]
        public void Verified_RunsTheHashedScripts_AfterTheFilesChanged() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            // Swapped after hashing: the main script, and a module that is only imported later.
            Write("Scripts/actions.py", "def draw(): return 'TAMPERED MAIN'\n");
            Write("Scripts/helper.py", "def value(): return 'TAMPERED IMPORT'\n");

            Assert.AreEqual("ORIGINAL", Run("print draw()"));
        }

        [Test]
        public void Verified_CannotImportAFileAddedAfterHashing() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Write("Scripts/late.py", "x = 1\n");

            StringAssert.Contains("No module named late", Run("import late"));
        }

        [Test]
        public void Verified_ImportsPackagesAndTheBuiltInLibrary() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Assert.AreEqual(
                "pkg 7 P(x=1, y=2)",
                Run("import pkg, pkg.inner, collections\nprint pkg.name, pkg.inner.v, collections.namedtuple('P', 'x y')(1, 2)"));
        }

        [Test]
        public void Verified_ImportsAModule_AfterItsFileWasDeleted() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.Delete(PathOf("Scripts/helper.py"));

            Assert.AreEqual("ORIGINAL", Run("print draw()"));
        }

        [Test]
        public void Verified_ImportsAPackage_AfterItsFolderWasDeleted() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Directory.Delete(PathOf("Scripts/pkg"), true);

            Assert.AreEqual("pkg 7", Run("import pkg, pkg.inner\nprint pkg.name, pkg.inner.v"));
        }

        [Test]
        public void Verified_ImportsEverything_AfterTheScriptsFolderWasDeleted() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Directory.Delete(PathOf("Scripts"), true);

            Assert.AreEqual("ORIGINAL pkg 7", Run("import pkg, pkg.inner\nprint draw(), pkg.name, pkg.inner.v"));
        }

        [Test]
        public void Verified_ImportsAModule_AfterItsFileWasRenamedToAnotherCase() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            File.Move(PathOf("Scripts/helper.py"), PathOf("Scripts/helper.renamed"));
            File.Move(PathOf("Scripts/helper.renamed"), PathOf("Scripts/HELPER.py"));

            Assert.AreEqual("ORIGINAL", Run("print draw()"));
        }

        [Test]
        public void Verified_CannotImportAPackageAddedAfterHashing() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            Write("Scripts/latepkg/__init__.py", "x = 1\n");

            StringAssert.Contains("No module named latepkg", Run("import latepkg"));
        }

        [Test]
        public void DeveloperMode_WithNoSnapshot_CannotImportADeletedModule() {
            File.Delete(PathOf("Scripts/helper.py"));

            StringAssert.Contains("No module named helper", Run("print draw()"));
        }

        [Test]
        public void Verified_IgnoresTheLibraryFolderOnDisk() {
            Directory.CreateDirectory(PythonFileSource.LibraryDirectory);
            var dropped = Path.Combine(PythonFileSource.LibraryDirectory, "dropped_in.py");
            var keyword = Path.Combine(PythonFileSource.LibraryDirectory, "keyword.py");
            var originalKeyword = File.Exists(keyword) ? File.ReadAllBytes(keyword) : null;
            try {
                File.WriteAllText(dropped, "x = 1\n");
                File.WriteAllText(keyword, "kwlist = ['TAMPERED']\n");
                GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

                StringAssert.Contains("No module named dropped_in", Run("import dropped_in"));
                Assert.AreEqual("and", Run("import keyword\nprint keyword.kwlist[0]"));
            } finally {
                File.Delete(dropped);
                if (originalKeyword != null) File.WriteAllBytes(keyword, originalKeyword);
                else File.Delete(keyword);
            }
        }

        [Test]
        public void Verified_LetsScriptsReadAndWriteTheirOwnData() {
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));

            var data = PathOf("Scripts/data.txt");
            var code =
                "f = open(r'" + data + "'); a = f.read(); f.close()\n"
                + "f = open(r'" + data + "2', 'w'); f.write('written'); f.close()\n"
                + "f = open(r'" + data + "2'); b = f.read(); f.close()\n"
                + "print a + '|' + b";

            Assert.AreEqual("data file|written", Run(code));
        }

        [Test]
        public void DeveloperMode_CannotImportAPythonFileOutsideTheGameFolder() {
            var outside = WriteOutside("shared.py", "v = 'OUTSIDE'\n");
            var refused = new System.Collections.Generic.List<string>();
            PythonFileSource.ImportRefused = refused.Add;
            PythonFileSource.UseGameDirectory(_gameDirectory);

            StringAssert.Contains("No module named shared", Run(AddToImportPath(OutsideFolder) + "import shared\nprint shared.v"));
            StringAssert.Contains("No module named shared", Run(AddToImportPath(OutsideFolder) + "import shared\nprint shared.v"));

            // The game developer is told why, once for the file.
            CollectionAssert.AreEqual(new[] { outside }, refused);
        }

        [Test]
        public void DeveloperMode_CannotImportAPackageOutsideTheGameFolder() {
            Directory.CreateDirectory(Path.Combine(OutsideFolder, "sharedpkg"));
            File.WriteAllText(Path.Combine(OutsideFolder, "sharedpkg", "__init__.py"), "v = 'OUTSIDE'\n");
            PythonFileSource.UseGameDirectory(_gameDirectory);

            StringAssert.Contains("No module named sharedpkg", Run(AddToImportPath(OutsideFolder) + "import sharedpkg\nprint sharedpkg.v"));
        }

        [Test]
        public void Verified_CannotImportAPythonFileOutsideTheGameFolder() {
            WriteOutside("shared.py", "v = 'OUTSIDE'\n");
            GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            PythonFileSource.UseGameDirectory(_gameDirectory);

            StringAssert.Contains("No module named shared", Run(AddToImportPath(OutsideFolder) + "import shared\nprint shared.v"));
        }

        [Test]
        public void ImportsFromAFolderOfTheGameThatAScriptAddsToTheImportPath([Values(false, true)] bool verified) {
            // Some games keep modules in a folder of their own and add it to the path themselves.
            Write("lib/extra.py", "v = 'FROM LIB'\n");
            if (verified) GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            PythonFileSource.UseGameDirectory(_gameDirectory);

            Assert.AreEqual("FROM LIB ORIGINAL", Run(AddToImportPath(PathOf("lib")) + "import extra\nprint extra.v, draw()"));
        }

        [Test]
        public void StillLoadsDotNetAssemblies([Values(false, true)] bool verified) {
            if (verified) GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            PythonFileSource.UseGameDirectory(_gameDirectory);

            Assert.AreEqual(
                "XmlDocument",
                Run("import clr\nclr.AddReference('System.Xml')\nfrom System.Xml import XmlDocument\nprint XmlDocument.__name__"));
        }

        [Test]
        public void NothingIsImportedFromAZipArchive([Values(false, true)] bool verified, [Values(false, true)] bool insideTheGame) {
            // Python opens an archive by itself, so its content is neither verified nor kept
            // to the game's folder.
            var archive = insideTheGame ? PathOf("Scripts/helpers.zip") : Path.Combine(OutsideFolder, "helpers.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archive));
            File.WriteAllBytes(archive, Convert.FromBase64String(ZipWithOneModule));
            if (verified) GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            PythonFileSource.UseGameDirectory(_gameDirectory);

            StringAssert.Contains("No module named zmod", Run(AddToImportPath(archive) + "import zmod\nprint zmod.v"));
        }

        [Test]
        public void TheZipImporterItselfCannotBeImported([Values(false, true)] bool verified) {
            if (verified) GameSnapshot.Install(GameSnapshot.Capture(_gameDirectory));
            PythonFileSource.UseGameDirectory(_gameDirectory);

            StringAssert.Contains("ImportError", Run("try:\n    import zipimport\n    print 'IMPORTED'\nexcept ImportError:\n    print 'ImportError'"));
        }

        [Test]
        public void DeveloperMode_ImportsTheGamesOwnFilesAsTheyAre() {
            PythonFileSource.UseGameDirectory(_gameDirectory);
            Write("Scripts/helper.py", "def value(): return 'EDITED BY A GAME DEVELOPER'\n");
            Write("Scripts/added.py", "v = 'ADDED'\n");

            Assert.AreEqual(
                "EDITED BY A GAME DEVELOPER ADDED (1, 2)",
                Run("import collections, added\nprint draw(), added.v, tuple(collections.namedtuple('P', 'x y')(1, 2))"));
        }

        [Test]
        public void WithNoGameRunning_PythonFilesAreReadFromAnywhere() {
            WriteOutside("shared.py", "v = 'OUTSIDE'\n");

            Assert.AreEqual("OUTSIDE", Run(AddToImportPath(OutsideFolder) + "import shared\nprint shared.v"));
        }

        [Test]
        public void DeveloperMode_WithNoSnapshot_RunsTheFilesAsTheyAre() {
            Write("Scripts/helper.py", "def value(): return 'EDITED BY A GAME DEVELOPER'\n");

            Assert.AreEqual(
                "EDITED BY A GAME DEVELOPER (1, 2)",
                Run("import collections\nprint draw(), tuple(collections.namedtuple('P', 'x y')(1, 2))"));
        }
    }
}
