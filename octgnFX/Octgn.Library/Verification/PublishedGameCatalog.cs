using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// A place published games can be fetched from, such as a package feed.
    /// </summary>
    public interface IPublishedGameSource
    {
        string Name { get; }

        /// <summary>
        /// Looks for one version of a game.
        /// </summary>
        /// <param name="files">
        /// Every file of the package of that version: its path inside the package and a way to
        /// open it. Null when the source has the game, but not in that version.
        /// </param>
        /// <returns>False when the source doesn't have the game in any version.</returns>
        /// <exception cref="Exception">The source could not be read.</exception>
        bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files);
    }

    /// <summary>
    /// Works out the published hash of game versions, and remembers the answers for a while, so
    /// that a package is not downloaded again for every table.
    /// </summary>
    public sealed class PublishedGameCatalog
    {
        private sealed class Entry
        {
            public PublishedGame Published;
            public DateTime Expires;
        }

        private const int MaxEntries = 4096;

        private readonly object _lock = new object();
        private readonly IPublishedGameSource[] _sources;
        private readonly Func<DateTime> _now;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<PublishedGame>> _running = new Dictionary<string, Task<PublishedGame>>(StringComparer.Ordinal);

        public PublishedGameCatalog(IEnumerable<IPublishedGameSource> sources, Func<DateTime> now = null) {
            if (sources == null) throw new ArgumentNullException(nameof(sources));

            _sources = new List<IPublishedGameSource>(sources).ToArray();
            _now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// How long a hash is trusted before the package is fetched again. A publisher can replace
        /// a package without changing its version, so it isn't kept forever.
        /// </summary>
        public TimeSpan KnownLifetime { get; set; } = TimeSpan.FromHours(1);

        /// <summary>
        /// How long "this version isn't published" is trusted. Short, because a version that was
        /// published a moment ago is exactly what players host next.
        /// </summary>
        public TimeSpan UnknownVersionLifetime { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// How long "this game isn't published here at all" is trusted.
        /// </summary>
        public TimeSpan NotPublishedLifetime { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Raised when a source could not be read, or a package could not be hashed.
        /// </summary>
        public event Action<string, Exception> Problem;

        /// <summary>
        /// A version with all four numbers set, so that 1.2 and 1.2.0.0 are the same version.
        /// </summary>
        public static Version Normalize(Version version) {
            if (version == null) throw new ArgumentNullException(nameof(version));

            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
        }

        /// <summary>
        /// Looks the game version up, waiting as long as it takes.
        /// </summary>
        public PublishedGame Lookup(Guid gameId, Version version) {
            return Start(gameId, version).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Looks the game version up, but doesn't wait longer than <paramref name="patience"/>.
        /// When that runs out the answer is <see cref="PublishedGame.None"/>, and the lookup
        /// carries on, so that the next table of the same game gets a real answer.
        /// </summary>
        public async Task<PublishedGame> LookupAsync(Guid gameId, Version version, TimeSpan patience) {
            var lookup = Start(gameId, version);

            if (!lookup.IsCompleted) {
                var first = await Task.WhenAny(lookup, Task.Delay(patience)).ConfigureAwait(false);
                if (first != lookup) {
                    Report($"Looking up the published copy of {gameId} {version} took longer than {patience.TotalSeconds:0.#}s.", null);
                    return PublishedGame.None;
                }
            }

            return await lookup.ConfigureAwait(false);
        }

        private Task<PublishedGame> Start(Guid gameId, Version version) {
            version = Normalize(version);

            var key = gameId.ToString("N") + " " + version;

            lock (_lock) {
                Entry entry;
                if (_entries.TryGetValue(key, out entry) && entry.Expires > _now()) return Task.FromResult(entry.Published);

                Task<PublishedGame> running;
                if (_running.TryGetValue(key, out running)) return running;

                running = Task.Run(() => {
                    try {
                        return Fetch(key, gameId, version);
                    } finally {
                        lock (_lock) {
                            _running.Remove(key);
                        }
                    }
                });
                _running.Add(key, running);

                return running;
            }
        }

        private PublishedGame Fetch(string key, Guid gameId, Version version) {
            var gameSeen = false;
            var failed = false;
            PublishedGame found = null;

            foreach (var source in _sources) {
                try {
                    IEnumerable<KeyValuePair<string, Func<Stream>>> files;
                    if (!source.TryFind(gameId, version, out files)) continue;

                    gameSeen = true;

                    if (files == null) continue;

                    found = PublishedGame.Known(PublishedGame.HashPackage(files));
                    break;
                } catch (Exception ex) {
                    failed = true;
                    Report($"Could not get the published copy of {gameId} {version} from {source.Name}.", ex);
                }
            }

            lock (_lock) {
                if (found != null) return Remember(key, found, KnownLifetime);

                if (failed) {
                    // Not knowing is not the same as knowing there is nothing. Keep an earlier
                    // answer if there is one, and otherwise say nothing and ask again next time.
                    Entry earlier;
                    return _entries.TryGetValue(key, out earlier) ? earlier.Published : PublishedGame.None;
                }

                return gameSeen
                    ? Remember(key, PublishedGame.UnknownVersion, UnknownVersionLifetime)
                    : Remember(key, PublishedGame.None, NotPublishedLifetime);
            }
        }

        private PublishedGame Remember(string key, PublishedGame published, TimeSpan lifetime) {
            // Anybody can ask for a table of any game id and version, so the list must not grow without end.
            if (_entries.Count >= MaxEntries && !_entries.ContainsKey(key)) _entries.Clear();

            _entries[key] = new Entry { Published = published, Expires = _now() + lifetime };

            return published;
        }

        private void Report(string message, Exception exception) {
            var handler = Problem;
            if (handler == null) return;

            try {
                handler(message, exception);
            } catch {
                // A listener that fails must not change the answer.
            }
        }
    }
}
