using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// The published copies that were worked out so far: for a game id and a version, the
    /// fingerprint of the published package. An entry is written down once and kept for good,
    /// so a package is downloaded and hashed a single time, and a table of a version that was
    /// hosted before does not depend on the feed. Only the values are kept, never the packages.
    ///
    /// The file holds one entry per line: the game id, the version and the fingerprint,
    /// separated by spaces. To have one version worked out again, remove its line and restart
    /// the hosting service.
    /// </summary>
    public sealed class PublishedGameIndex
    {
        private readonly object _lock = new object();
        private readonly string _path;
        private readonly Dictionary<string, PublishedGame> _entries = new Dictionary<string, PublishedGame>(StringComparer.Ordinal);
        private bool _loaded;

        /// <param name="path">The file the entries are kept in, or null to keep them in memory only.</param>
        public PublishedGameIndex(string path = null) {
            _path = string.IsNullOrWhiteSpace(path) ? null : path;
        }

        /// <summary>
        /// Raised when the file could not be read or written. The index carries on in memory.
        /// </summary>
        public event Action<string, Exception> Problem;

        public int Count {
            get {
                lock (_lock) {
                    Load();
                    return _entries.Count;
                }
            }
        }

        /// <summary>
        /// The name an entry goes by: the game id and the version with all four numbers.
        /// </summary>
        public static string Key(Guid gameId, Version version) {
            if (version == null) throw new ArgumentNullException(nameof(version));

            var normal = new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

            return gameId.ToString("D") + " " + normal;
        }

        public bool TryGet(Guid gameId, Version version, out PublishedGame published) {
            lock (_lock) {
                Load();
                return _entries.TryGetValue(Key(gameId, version), out published);
            }
        }

        /// <summary>
        /// Every version of a game there is an entry for.
        /// </summary>
        public Version[] Versions(Guid gameId) {
            var prefix = gameId.ToString("D") + " ";
            var versions = new List<Version>();

            lock (_lock) {
                Load();

                foreach (var key in _entries.Keys) {
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) versions.Add(Version.Parse(key.Substring(prefix.Length)));
                }
            }

            return versions.ToArray();
        }

        /// <summary>
        /// Writes an entry down. The first entry for a version stays: a later one is ignored.
        /// </summary>
        /// <returns>The entry the index holds for the version afterwards.</returns>
        public PublishedGame Add(Guid gameId, Version version, PublishedGame published) {
            if (published == null) throw new ArgumentNullException(nameof(published));
            if (published.Status != PublishedGameStatus.Known) throw new ArgumentException("Only a known published copy is kept.", nameof(published));

            var key = Key(gameId, version);

            lock (_lock) {
                Load();

                PublishedGame earlier;
                if (_entries.TryGetValue(key, out earlier)) return earlier;

                _entries.Add(key, published);

                if (_path != null) {
                    try {
                        var folder = Path.GetDirectoryName(Path.GetFullPath(_path));
                        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

                        File.AppendAllText(_path, key + " " + published.Fingerprint + Environment.NewLine, Encoding.ASCII);
                    } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException) {
                        Report($"The published copy of {key} could not be written to {_path}. It is kept until the service restarts.", ex);
                    }
                }

                return published;
            }
        }

        // Called with the lock held.
        private void Load() {
            if (_loaded) return;
            _loaded = true;

            if (_path == null) return;

            string[] lines;
            try {
                if (!File.Exists(_path)) return;

                lines = File.ReadAllLines(_path);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException) {
                Report($"The published copies in {_path} could not be read. They are worked out again when they are needed.", ex);
                return;
            }

            var unreadable = 0;
            foreach (var line in lines) {
                if (string.IsNullOrWhiteSpace(line)) continue;

                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                Guid gameId;
                Version version;
                PublishedGame published;
                if (parts.Length != 3
                    || !Guid.TryParse(parts[0], out gameId)
                    || !Version.TryParse(parts[1], out version)
                    || !PublishedGame.TryKnown(parts[2], out published)) {
                    unreadable++;
                    continue;
                }

                var key = Key(gameId, version);
                if (!_entries.ContainsKey(key)) _entries.Add(key, published);
            }

            if (unreadable > 0) Report($"{unreadable} line(s) of {_path} could not be read and were skipped.", null);
        }

        private void Report(string message, Exception exception) {
            var handler = Problem;
            if (handler == null) return;

            try {
                handler(message, exception);
            } catch {
                // A listener that fails must not change what the index does.
            }
        }
    }
}
