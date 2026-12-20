using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// The game files as they were when the game was hashed. Once a snapshot is installed,
    /// everything that loads a file the game hash covers gets the hashed content, so what
    /// runs is what was hashed, whatever happens to the files on disk afterwards.
    /// </summary>
    /// <remarks>
    /// Every file is read from disk once, when the snapshot is taken, and whoever loads it
    /// gets those bytes. Scripts and the game definition are kept for as long as the snapshot
    /// is. Card data is large and is loaded once, so its bytes are let go when the cards are
    /// loaded, see <see cref="ReleaseCardData"/>.
    /// </remarks>
    public sealed class GameSnapshot
    {
        private static volatile GameSnapshot _current;

        private readonly string _root;
        // Never changed once it is here: releasing card data puts a smaller one in its place,
        // so a reader on another thread always has a whole dictionary.
        private volatile Dictionary<string, byte[]> _content;
        private readonly Lazy<HashSet<string>> _folders;

        private GameSnapshot(string root, GameManifest manifest, Dictionary<string, byte[]> content) {
            _root = root;
            Manifest = manifest;
            _content = content;
            _folders = new Lazy<HashSet<string>>(ListFolders);
        }

        /// <summary>
        /// The snapshot every loader in this process reads through, or null to read files as they are.
        /// </summary>
        public static GameSnapshot Current => _current;

        /// <summary>
        /// Makes every loader in this process read the covered files of one game through
        /// <paramref name="snapshot"/>. Pass null to go back to reading files as they are.
        /// </summary>
        public static void Install(GameSnapshot snapshot) {
            _current = snapshot;
        }

        /// <summary>
        /// The game folder the snapshot was taken of.
        /// </summary>
        public string GameDirectory => _root.TrimEnd(Path.DirectorySeparatorChar);

        public GameManifest Manifest { get; }

        /// <summary>
        /// The game hash. See <see cref="GameManifest"/>.
        /// </summary>
        public string Hash => Manifest.Hash;

        /// <summary>
        /// Reads and hashes every file of the game folder that the game hash covers, and keeps
        /// what it read: each file is hashed and loaded from the same bytes.
        /// </summary>
        public static GameSnapshot Capture(string gameDirectory) {
            if (gameDirectory == null) throw new ArgumentNullException(nameof(gameDirectory));

            var root = WithTrailingSeparator(Path.GetFullPath(gameDirectory));
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Game folder '{gameDirectory}' does not exist.");

            var hashes = new List<KeyValuePair<string, string>>();
            var content = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) {
                var path = GameManifest.CanonicalPath(file.Substring(root.Length));
                if (!GameManifest.IsCovered(path)) continue;

                var bytes = File.ReadAllBytes(file);
                content[path] = bytes;
                hashes.Add(new KeyValuePair<string, string>(path, GameManifest.HashBytes(bytes)));
            }

            return new GameSnapshot(root, GameManifest.Create(hashes), content);
        }

        /// <summary>
        /// Lets go of the hashed card data, for when the cards have been loaded from it. The
        /// scripts and the definition stay. Card data that is read after this comes from disk
        /// again, and is refused if it is not what was hashed.
        /// </summary>
        public void ReleaseCardData() {
            var content = _content;
            var kept = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var file in content) {
                if (!GameManifest.IsCardData(file.Key)) kept.Add(file.Key, file.Value);
            }

            if (kept.Count != content.Count) _content = kept;
        }

        /// <summary>
        /// Whether the snapshot answers for this file: it is in the game folder, and it is of
        /// a kind the game hash covers. That is true for a file that did not exist when the
        /// snapshot was taken too. Such a file does not exist as far as the game goes.
        /// </summary>
        public bool Covers(string path) {
            string canonicalPath;
            return TryGetCanonicalPath(path, out canonicalPath);
        }

        /// <summary>
        /// Whether the file was there when the snapshot was taken.
        /// </summary>
        public bool Contains(string path) {
            string canonicalPath;
            return TryGetCanonicalPath(path, out canonicalPath) && Manifest.Contains(canonicalPath);
        }

        /// <summary>
        /// Whether the folder held one of the snapshot's files when the snapshot was taken,
        /// directly or further down. The game folder itself always did.
        /// </summary>
        public bool ContainsFolder(string path) {
            if (string.IsNullOrEmpty(path)) return false;

            string fullPath;
            try {
                fullPath = WithTrailingSeparator(Path.GetFullPath(path));
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }

            if (!fullPath.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return false;
            if (fullPath.Length == _root.Length) return true;

            return _folders.Value.Contains(GameManifest.CanonicalPath(fullPath.Substring(_root.Length)));
        }

        /// <summary>
        /// Every folder that holds one of the snapshot's files, as a canonical path with a slash at the end.
        /// </summary>
        private HashSet<string> ListFolders() {
            var folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Manifest.Files) {
                var path = file.Key;
                for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1)) {
                    folders.Add(path.Substring(0, slash + 1));
                }
            }
            return folders;
        }

        /// <summary>
        /// The full paths of the files that were there when the snapshot was taken. A path is
        /// in lowercase from the game folder on, as the manifest has it.
        /// </summary>
        public IEnumerable<string> Files {
            get {
                foreach (var file in Manifest.Files) {
                    yield return _root + file.Key.Replace('/', Path.DirectorySeparatorChar);
                }
            }
        }

        /// <summary>
        /// The hashed content of a file that the snapshot <see cref="Covers"/>. The caller gets
        /// its own copy, so nothing it does to the bytes changes what the next reader gets.
        /// </summary>
        /// <exception cref="FileNotFoundException">The file was not there when the snapshot was taken.</exception>
        /// <exception cref="InvalidDataException">
        /// The file is card data that was released, and it changed or was removed since the snapshot was taken.
        /// </exception>
        public byte[] Read(string path) {
            bool kept;
            var bytes = Content(path, out kept);

            return kept ? (byte[])bytes.Clone() : bytes;
        }

        /// <summary>
        /// The hashed content of a file. When <paramref name="kept"/> is set the array is the
        /// snapshot's own copy, and must not get out of this class where it could be changed.
        /// </summary>
        private byte[] Content(string path, out bool kept) {
            kept = false;

            string canonicalPath;
            if (!TryGetCanonicalPath(path, out canonicalPath))
                throw new ArgumentException($"'{path}' is not a file the game hash covers.", nameof(path));

            string expectedHash;
            if (!Manifest.TryGetFileHash(canonicalPath, out expectedHash))
                throw new FileNotFoundException("The file was added to the game after the game was verified.", path);

            byte[] bytes;
            if (_content.TryGetValue(canonicalPath, out bytes)) {
                kept = true;
                return bytes;
            }

            // Only card data that was released gets here. Nothing reads it again once the cards
            // are loaded, but if something does it still gets what was hashed, or nothing.
            try {
                bytes = File.ReadAllBytes(path);
            } catch (FileNotFoundException ex) {
                throw new InvalidDataException($"'{path}' was removed after the game was verified.", ex);
            } catch (DirectoryNotFoundException ex) {
                throw new InvalidDataException($"'{path}' was removed after the game was verified.", ex);
            }

            if (GameManifest.HashBytes(bytes) != expectedHash)
                throw new InvalidDataException($"'{path}' changed after the game was verified.");

            return bytes;
        }

        /// <summary>
        /// The text of a file that has to be part of the verified game, such as a script the
        /// game runs. Unlike <see cref="ReadAllText"/> this never falls back to the file on
        /// disk, which could hold anything.
        /// </summary>
        /// <exception cref="FileNotFoundException">
        /// The snapshot does not hold the file: it is outside the game folder, it is not of a
        /// kind the game hash covers, or it was not there when the snapshot was taken.
        /// </exception>
        public string ReadText(string path) {
            if (!Contains(path))
                throw new FileNotFoundException("This file is not one of the game's verified files, so it was not used.", path);

            bool kept;
            return Decode(Content(path, out kept));
        }

        /// <summary>
        /// The bytes of a file: the hashed content if the installed snapshot covers the file,
        /// and the file as it is on disk otherwise.
        /// </summary>
        public static byte[] ReadAllBytes(string path) {
            var snapshot = _current;
            if (snapshot != null && snapshot.Covers(path)) return snapshot.Read(path);

            return File.ReadAllBytes(path);
        }

        /// <summary>
        /// Like <see cref="File.ReadAllText(string)"/>, over <see cref="ReadAllBytes"/>.
        /// </summary>
        public static string ReadAllText(string path) {
            var snapshot = _current;
            if (snapshot == null || !snapshot.Covers(path)) return File.ReadAllText(path);

            bool kept;
            return Decode(snapshot.Content(path, out kept));
        }

        private static string Decode(byte[] bytes) {
            using (var reader = new StreamReader(new MemoryStream(bytes, false), Encoding.UTF8, true)) {
                return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// A read-only stream over <see cref="ReadAllBytes"/>.
        /// </summary>
        public static Stream OpenRead(string path) {
            var snapshot = _current;
            if (snapshot != null && snapshot.Covers(path)) {
                // A stream that can't be written to, and that doesn't hand out its buffer.
                bool kept;
                return new MemoryStream(snapshot.Content(path, out kept), false);
            }

            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        private bool TryGetCanonicalPath(string path, out string canonicalPath) {
            canonicalPath = null;
            if (string.IsNullOrEmpty(path)) return false;

            string fullPath;
            try {
                fullPath = Path.GetFullPath(path);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }

            if (!fullPath.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return false;

            var relative = GameManifest.CanonicalPath(fullPath.Substring(_root.Length));
            if (!GameManifest.IsCovered(relative)) return false;

            canonicalPath = relative;
            return true;
        }

        private static string WithTrailingSeparator(string directory) {
            var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed + Path.DirectorySeparatorChar;
        }
    }
}
