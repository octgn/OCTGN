using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// The list of files that decide how a game plays, with a hash for each file, and one
    /// hash for the whole list. Two installs of the same game version produce the same
    /// <see cref="Hash"/>, and so does the published package they were installed from.
    /// </summary>
    /// <remarks>
    /// The text form is fixed, because the client and the hosting service must build exactly
    /// the same bytes. Change it only together with <see cref="CurrentFormat"/>.
    ///  - One line per file: the SHA-256 of the file's raw bytes as lowercase hex, two
    ///    spaces, then the path relative to the game folder.
    ///  - The path uses '/' and is lowercased with the invariant culture.
    ///  - Lines are sorted by ordinal comparison of the path. Each line ends with LF.
    ///  - The game hash is the SHA-256 of that text encoded as UTF-8 without a byte order mark.
    /// </remarks>
    public sealed class GameManifest
    {
        /// <summary>
        /// The version of the rules above. It travels with the hash, so that the rules can change later.
        /// </summary>
        public const string CurrentFormat = "1";

        private const string DefinitionFile = "definition.xml";
        private const string SetsFolder = "sets/";

        private readonly SortedDictionary<string, string> _files;

        private GameManifest(SortedDictionary<string, string> files) {
            _files = files;

            var text = new StringBuilder();
            foreach (var file in _files) {
                text.Append(file.Value).Append("  ").Append(file.Key).Append('\n');
            }
            Text = text.ToString();
            Hash = HashBytes(new UTF8Encoding(false).GetBytes(Text));
        }

        /// <summary>
        /// The game hash, as 64 lowercase hex characters.
        /// </summary>
        public string Hash { get; }

        /// <summary>
        /// The text that <see cref="Hash"/> is the hash of.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// File hashes by canonical path, in manifest order.
        /// </summary>
        public IEnumerable<KeyValuePair<string, string>> Files => _files;

        public int Count => _files.Count;

        public bool Contains(string canonicalPath) {
            return canonicalPath != null && _files.ContainsKey(canonicalPath);
        }

        public bool TryGetFileHash(string canonicalPath, out string hash) {
            hash = null;
            return canonicalPath != null && _files.TryGetValue(canonicalPath, out hash);
        }

        /// <summary>
        /// Builds a manifest from canonical paths and their file hashes. Paths that
        /// <see cref="IsCovered"/> rejects are an error, and so is a path that appears twice.
        /// </summary>
        public static GameManifest Create(IEnumerable<KeyValuePair<string, string>> files) {
            if (files == null) throw new ArgumentNullException(nameof(files));

            var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files) {
                if (!IsCovered(file.Key))
                    throw new ArgumentException($"'{file.Key}' is not a canonical path of a file the game hash covers.", nameof(files));
                if (!IsFileHash(file.Value))
                    throw new ArgumentException($"'{file.Value}' is not a SHA-256 hash in lowercase hex.", nameof(files));
                if (sorted.ContainsKey(file.Key))
                    throw new InvalidDataException($"The game contains '{file.Key}' more than once.");

                sorted.Add(file.Key, file.Value);
            }
            return new GameManifest(sorted);
        }

        /// <summary>
        /// Turns a path relative to the game folder into the form the manifest uses.
        /// </summary>
        public static string CanonicalPath(string relativePath) {
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));

            return relativePath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        }

        /// <summary>
        /// Whether the game hash covers the file at this canonical path: the game definition,
        /// every Python file, and every XML file under Sets.
        /// </summary>
        public static bool IsCovered(string canonicalPath) {
            if (string.IsNullOrEmpty(canonicalPath)) return false;
            if (canonicalPath != CanonicalPath(canonicalPath)) return false;

            if (canonicalPath == DefinitionFile) return true;
            if (canonicalPath.EndsWith(".py", StringComparison.Ordinal)) return true;

            return IsCardData(canonicalPath);
        }

        /// <summary>
        /// Whether the file at this canonical path is card data: an XML file under Sets. Card
        /// data can run to hundreds of megabytes, and it is loaded once, when the table opens.
        /// So unlike the definition and the Python files, its hashed content is only held
        /// until then. See <see cref="GameSnapshot.ReleaseCardData"/>.
        /// </summary>
        public static bool IsCardData(string canonicalPath) {
            if (string.IsNullOrEmpty(canonicalPath)) return false;

            return canonicalPath.StartsWith(SetsFolder, StringComparison.Ordinal)
                && canonicalPath.EndsWith(".xml", StringComparison.Ordinal);
        }

        /// <summary>
        /// The canonical paths whose hash differs between the two manifests, or that only one of them has.
        /// </summary>
        public IEnumerable<string> Differences(GameManifest other) {
            if (other == null) throw new ArgumentNullException(nameof(other));

            return _files.Keys.Union(other._files.Keys)
                .Where(path => {
                    string mine, theirs;
                    return !_files.TryGetValue(path, out mine)
                        || !other._files.TryGetValue(path, out theirs)
                        || mine != theirs;
                })
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }

        public static string HashBytes(byte[] bytes) {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));

            using (var sha = SHA256.Create()) {
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string HashStream(Stream stream) {
            if (stream == null) throw new ArgumentNullException(nameof(stream));

            using (var sha = SHA256.Create()) {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        private static string ToHex(byte[] hash) {
            var hex = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) {
                hex.Append(b.ToString("x2"));
            }
            return hex.ToString();
        }

        private static bool IsFileHash(string hash) {
            if (hash == null || hash.Length != 64) return false;

            foreach (var c in hash) {
                var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex) return false;
            }
            return true;
        }
    }
}
