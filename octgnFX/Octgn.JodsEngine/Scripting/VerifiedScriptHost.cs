using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

using IronPython.Hosting;

using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;

using Octgn.Library.Verification;

namespace Octgn.Scripting
{
    /// <summary>
    /// The host of the Python runtime that game scripts run in. It makes every Python file
    /// that an <c>import</c> looks for go through <see cref="PythonFileSource"/>.
    /// </summary>
    public sealed class VerifiedScriptHost : ScriptHost
    {
        private static readonly VerifiedPlatformAdaptationLayer Pal = new VerifiedPlatformAdaptationLayer();

        public override PlatformAdaptationLayer PlatformAdaptationLayer => Pal;

        // Python can also import from a zip archive, and it opens the archive itself, past
        // the file access above. An archive is not part of what is verified, so the importer
        // for archives is taken out and its module can't be imported.
        private const string TurnOffZipImports =
            "import sys\n"
            + "sys.path_hooks[:] = [hook for hook in sys.path_hooks if getattr(hook, '__name__', '') != 'zipimporter']\n"
            + "sys.path_importer_cache.clear()\n"
            + "sys.modules['zipimport'] = None\n";

        /// <summary>
        /// Creates the Python engine that game scripts run in: Python files come through
        /// <see cref="PythonFileSource"/>, and nothing is imported from a zip archive, in
        /// developer mode too.
        /// </summary>
        public static ScriptEngine CreateEngine() {
            var setup = Python.CreateRuntimeSetup(null);
            setup.HostType = typeof(VerifiedScriptHost);
            var engine = Python.GetEngine(new ScriptRuntime(setup));
            engine.CreateScriptSourceFromString(TurnOffZipImports, SourceCodeKind.Statements).Execute(engine.CreateScope());
            return engine;
        }
    }

    /// <summary>
    /// File access for the Python runtime. Python files go through <see cref="PythonFileSource"/>,
    /// and so do the questions an <c>import</c> asks before it opens one: whether a folder is
    /// there, and how a name in it is spelled. So an import does not depend on what is on disk.
    /// Every other file is left alone, so scripts can still read and write their own data.
    /// </summary>
    [Serializable]
    public sealed class VerifiedPlatformAdaptationLayer : PlatformAdaptationLayer
    {
        public override bool FileExists(string path) {
            switch (PythonFileSource.Locate(path)) {
                case PythonFileOrigin.BuiltIn:
                case PythonFileOrigin.Snapshot:
                    return true;
                case PythonFileOrigin.Missing:
                    return false;
                default:
                    return base.FileExists(path);
            }
        }

        public override bool DirectoryExists(string path) {
            return PythonFileSource.IsVerifiedFolder(path) || base.DirectoryExists(path);
        }

        public override string[] GetFileSystemEntries(string path, string searchPattern, bool includeFiles, bool includeDirectories) {
            string[] entries;
            if (PythonFileSource.TryFindForImport(path, searchPattern, includeFiles, includeDirectories, out entries))
                return entries;

            return base.GetFileSystemEntries(path, searchPattern, includeFiles, includeDirectories);
        }

        public override Stream OpenInputFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize) {
            return OpenVerified(path, mode, access)
                ?? base.OpenInputFileStream(path, mode, access, share, bufferSize);
        }

        public override Stream OpenFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize) {
            return OpenVerified(path, mode, access)
                ?? base.OpenFileStream(path, mode, access, share, bufferSize);
        }

        /// <summary>
        /// The verified content of a Python file that is opened for reading, or null if the
        /// file is to be opened from disk as usual.
        /// </summary>
        private static Stream OpenVerified(string path, FileMode mode, FileAccess access) {
            if (mode != FileMode.Open || access != FileAccess.Read) return null;

            switch (PythonFileSource.Locate(path)) {
                case PythonFileOrigin.BuiltIn:
                case PythonFileOrigin.Snapshot:
                    return new MemoryStream(PythonFileSource.Read(path), false);
                case PythonFileOrigin.Missing:
                    throw new FileNotFoundException("This Python file is not part of OCTGN or of the game.", path);
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Where the content of a Python file comes from. See <see cref="PythonFileSource"/>.
    /// </summary>
    public enum PythonFileOrigin
    {
        /// <summary>The file is read from disk as it is: a Python file of the game when no snapshot is installed, and any file that is not Python.</summary>
        Disk,
        /// <summary>One of OCTGN's own library modules, built into the OCTGN assembly.</summary>
        BuiltIn,
        /// <summary>A file of the game, from the installed <see cref="GameSnapshot"/>.</summary>
        Snapshot,
        /// <summary>The file does not exist as far as scripts go, whatever is on disk.</summary>
        Missing
    }

    /// <summary>
    /// Decides which Python files game scripts can import, and where their content comes from.
    ///  - OCTGN's own library modules come from inside the OCTGN assembly, never from disk.
    ///  - While a <see cref="GameSnapshot"/> is installed, Python files in the game folder come
    ///    from the snapshot, and a Python file anywhere else does not exist.
    ///  - With no snapshot installed, as in developer mode, the Python files of the game that
    ///    is running are read from disk as they are. A Python file anywhere else does not
    ///    exist there either, so that a game can't be built on an import that the players'
    ///    tables refuse. See <see cref="UseGameDirectory"/>.
    /// </summary>
    public static class PythonFileSource
    {
        private const string LibraryResourcePrefix = "PyLib_";

        // The full path of the running game's folder with a separator at the end, or null.
        private static volatile string _gameDirectory;

        private static readonly HashSet<string> RefusedImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Called once for each Python file that is on disk but was kept from the scripts
        /// because it is outside the game's folder, with its path. A game developer gets told
        /// here why an import that used to work no longer does.
        /// </summary>
        public static Action<string> ImportRefused { get; set; }

        /// <summary>
        /// Names the folder of the game whose scripts run, or null when no game does. With no
        /// snapshot installed, only Python files in this folder and the library modules can
        /// be imported, the same as at a verified table.
        /// </summary>
        public static void UseGameDirectory(string gameDirectory) {
            string root = null;
            if (!string.IsNullOrEmpty(gameDirectory)) {
                var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
                root = Path.GetFullPath(gameDirectory).TrimEnd(separators) + Path.DirectorySeparatorChar;
            }

            _gameDirectory = root;
            lock (RefusedImports) {
                RefusedImports.Clear();
            }
        }

        private static readonly Lazy<Dictionary<string, byte[]>> LibraryModules
            = new Lazy<Dictionary<string, byte[]>>(LoadLibraryModules);

        /// <summary>
        /// The folder that OCTGN's own Python library modules appear to be in. It goes on the
        /// import path. Nothing is read from it.
        /// </summary>
        public static string LibraryDirectory
            => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripting", "Lib");

        public static PythonFileOrigin Locate(string path) {
            if (path == null || !path.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) return PythonFileOrigin.Disk;

            string moduleFile;
            if (TryGetLibraryModuleFile(path, out moduleFile)) {
                // Everything in the library folder is answered from the built-in modules.
                // A module that is not built in does not exist, whatever the folder holds on disk.
                return LibraryModules.Value.ContainsKey(moduleFile) ? PythonFileOrigin.BuiltIn : PythonFileOrigin.Missing;
            }

            var snapshot = GameSnapshot.Current;
            if (snapshot != null) return snapshot.Contains(path) ? PythonFileOrigin.Snapshot : PythonFileOrigin.Missing;

            var gameDirectory = _gameDirectory;
            if (gameDirectory == null || IsInside(gameDirectory, path)) return PythonFileOrigin.Disk;

            ReportRefusedImport(path);
            return PythonFileOrigin.Missing;
        }

        private static bool IsInside(string directoryWithSeparator, string path) {
            try {
                return Path.GetFullPath(path).StartsWith(directoryWithSeparator, StringComparison.OrdinalIgnoreCase);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }
        }

        /// <summary>
        /// An import tries a name in every folder of its path, so most of what is asked for
        /// was never there. Only a file that is really on disk is worth a message, once.
        /// </summary>
        private static void ReportRefusedImport(string path) {
            var report = ImportRefused;
            if (report == null) return;

            try {
                if (!File.Exists(path)) return;
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException) {
                return;
            }

            lock (RefusedImports) {
                if (!RefusedImports.Add(path)) return;
            }
            report(path);
        }

        /// <summary>
        /// Whether a folder exists whatever is on disk: the library folder, and while a
        /// <see cref="GameSnapshot"/> is installed every folder that holds one of its files.
        /// </summary>
        public static bool IsVerifiedFolder(string path) {
            if (string.IsNullOrEmpty(path)) return false;
            if (IsLibraryFolder(path)) return true;

            var snapshot = GameSnapshot.Current;
            return snapshot != null && snapshot.ContainsFolder(path);
        }

        /// <summary>
        /// Answers an <c>import</c> that looks one name up in a folder, which it does to find
        /// out whether the name is there and how it is spelled. A Python file or a folder that
        /// <see cref="Locate"/> or <see cref="IsVerifiedFolder"/> answers for is found, or not
        /// found, without looking at the disk, and is spelled the way it was asked for.
        /// </summary>
        /// <returns>False if the question is left to the disk.</returns>
        public static bool TryFindForImport(string folder, string name, bool includeFiles, bool includeFolders, out string[] entries) {
            entries = null;
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name)) return false;
            // Only a plain name. A pattern is a script listing a folder, which is left alone.
            if (name.IndexOfAny(new[] { '*', '?', '/', '\\' }) >= 0) return false;

            string path;
            try {
                path = Path.Combine(folder, name);
            } catch (ArgumentException) {
                return false;
            }

            if (includeFiles) {
                switch (Locate(path)) {
                    case PythonFileOrigin.BuiltIn:
                    case PythonFileOrigin.Snapshot:
                        entries = new[] { path };
                        return true;
                    case PythonFileOrigin.Missing:
                        entries = new string[0];
                        return true;
                }
            }

            if (includeFolders) {
                if (IsVerifiedFolder(path)) {
                    entries = new[] { path };
                    return true;
                }
                // The library has no packages, whatever its folder holds on disk.
                if (GameSnapshot.Current != null && IsLibraryFolder(folder)) {
                    entries = new string[0];
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The content of a Python file, from wherever <see cref="Locate"/> says it comes from.
        /// The caller gets its own copy, so nothing it does to the bytes changes what the next
        /// import gets.
        /// </summary>
        public static byte[] Read(string path) {
            switch (Locate(path)) {
                case PythonFileOrigin.BuiltIn:
                    string moduleFile;
                    TryGetLibraryModuleFile(path, out moduleFile);
                    return (byte[])LibraryModules.Value[moduleFile].Clone();
                case PythonFileOrigin.Snapshot:
                    return GameSnapshot.Current.Read(path);
                case PythonFileOrigin.Missing:
                    throw new FileNotFoundException("This Python file is not part of OCTGN or of the game.", path);
                default:
                    return File.ReadAllBytes(path);
            }
        }

        /// <summary>
        /// The full path of a script of the game, from the path the game definition gives for it.
        /// </summary>
        public static string GameScriptPath(string gameDirectory, string declaredPath) {
            var relativePath = (declaredPath ?? string.Empty)
                .TrimStart('/', '\\')
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            try {
                return Path.Combine(gameDirectory, relativePath);
            } catch (ArgumentException) {
                // Not a usable path. Reading it fails, and that is reported as a script that could not be loaded.
                return relativePath;
            }
        }

        /// <summary>
        /// The text of a script the game definition declares. While a <see cref="GameSnapshot"/>
        /// is installed the script has to be one of its files, so a script outside the game
        /// folder, or one that is not a Python file, is refused instead of being read from
        /// disk. With no snapshot installed, as in developer mode, the file is read as it is.
        /// </summary>
        /// <exception cref="FileNotFoundException">A snapshot is installed and does not hold the script.</exception>
        public static string ReadGameScript(string path) {
            var snapshot = GameSnapshot.Current;
            if (snapshot == null) return File.ReadAllText(path);

            return snapshot.ReadText(path);
        }

        private static bool IsLibraryFolder(string path) {
            string fullPath;
            try {
                fullPath = Path.GetFullPath(path);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }

            var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            return string.Equals(
                fullPath.TrimEnd(separators),
                Path.GetFullPath(LibraryDirectory).TrimEnd(separators),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether the path is directly inside the library folder, and the file name if it is.
        /// </summary>
        private static bool TryGetLibraryModuleFile(string path, out string moduleFile) {
            moduleFile = null;

            string fullPath;
            try {
                fullPath = Path.GetFullPath(path);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.Equals(directory, Path.GetFullPath(LibraryDirectory), StringComparison.OrdinalIgnoreCase))
                return false;

            moduleFile = Path.GetFileName(fullPath);
            return true;
        }

        /// <summary>
        /// The library modules built into OCTGN, by file name. They are the PyLib_ entries of Resources.resx.
        /// </summary>
        private static Dictionary<string, byte[]> LoadLibraryModules() {
            var modules = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            var resources = Properties.Resources.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
            if (resources == null) return modules;

            foreach (DictionaryEntry resource in resources) {
                var name = resource.Key as string;
                var content = resource.Value as byte[];
                if (name == null || content == null) continue;
                if (!name.StartsWith(LibraryResourcePrefix, StringComparison.Ordinal)) continue;

                modules[name.Substring(LibraryResourcePrefix.Length) + ".py"] = content;
            }
            return modules;
        }
    }
}
