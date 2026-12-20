using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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

        /// <summary>
        /// Every version of a game the source has. None when it doesn't have the game.
        /// </summary>
        /// <exception cref="Exception">The source could not be read.</exception>
        IEnumerable<Version> Versions(Guid gameId);
    }

    /// <summary>
    /// Works out the published hash of game versions. A hash that was worked out is kept for
    /// good in a <see cref="PublishedGameIndex"/>, so a package is downloaded once. Only a few
    /// lookups run at a time, and the others wait their turn.
    /// A lookup that gets no answer says which of two things happened, because they call for
    /// different things. <see cref="PublishedGame.Busy"/>: it is still waiting for its turn,
    /// so asking again in a moment helps. <see cref="PublishedGame.Unavailable"/>: the feeds
    /// failed or are too slow, so asking again soon does not help.
    /// </summary>
    public sealed class PublishedGameCatalog
    {
        private sealed class Entry
        {
            public PublishedGame Published;
            public DateTime Expires;
        }

        private sealed class Running
        {
            public Task<PublishedGame> Task;
            // Set once the lookup has its turn and asks the feeds.
            public volatile bool AtTheFeeds;
        }

        private sealed class VersionList
        {
            public Version[] Versions;
            public DateTime Expires;
        }

        private const int MaxEntries = 4096;

        /// <summary>
        /// How many lookups run at the same time unless the catalog is told otherwise.
        /// </summary>
        public const int DefaultRunningLookups = 8;

        /// <summary>
        /// How many lookups may wait for their turn. Anybody can ask for a table of any game
        /// id and version, so the line must not grow without end.
        /// </summary>
        public const int MaxWaitingLookups = 256;

        private readonly object _lock = new object();
        private readonly IPublishedGameSource[] _sources;
        private readonly Func<DateTime> _now;
        private readonly PublishedGameIndex _index;
        private readonly SemaphoreSlim _turns;
        private readonly int _runningLookups;

        // What is known not to be published, for a while. What is published is in the index.
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<string, Running> _running = new Dictionary<string, Running>(StringComparer.Ordinal);
        // Which versions of a game the feeds have, for a while, and the questions about that
        // which are running.
        private readonly Dictionary<Guid, VersionList> _versionLists = new Dictionary<Guid, VersionList>();
        private readonly Dictionary<Guid, Task<Version[]>> _listing = new Dictionary<Guid, Task<Version[]>>();
        // Until when the feeds are taken to be in trouble: one failed, or took too long.
        private DateTime _troubleUntil = DateTime.MinValue;

        public PublishedGameCatalog(IEnumerable<IPublishedGameSource> sources, Func<DateTime> now = null,
                                    PublishedGameIndex index = null, int runningLookups = DefaultRunningLookups) {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (runningLookups < 1) throw new ArgumentOutOfRangeException(nameof(runningLookups));

            _sources = new List<IPublishedGameSource>(sources).ToArray();
            _now = now ?? (() => DateTime.UtcNow);
            _index = index ?? new PublishedGameIndex();
            _runningLookups = runningLookups;
            _turns = new SemaphoreSlim(runningLookups, runningLookups);
        }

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
        /// How long the list of the versions a game is published in is trusted. Short, so that
        /// a version published a moment ago is known to the tables that open next.
        /// </summary>
        public TimeSpan VersionListLifetime { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>
        /// How long the feeds are taken to be in trouble after one failed or took longer than a
        /// caller could wait. For that long, a lookup that is still waiting for its turn when
        /// its caller gives up is <see cref="PublishedGame.Unavailable"/> and not
        /// <see cref="PublishedGame.Busy"/>: the line is not moving because of the feeds, and
        /// nobody should be told to try again in a moment. Ends early when a feed answers.
        /// </summary>
        public TimeSpan TroubleLifetime { get; set; } = TimeSpan.FromMinutes(2);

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
            Running running;
            return Start(gameId, version, out running).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Looks the game version up, but doesn't wait longer than <paramref name="patience"/>.
        /// When that runs out, the lookup carries on, so that the answer is there when the
        /// table is asked for again, and the answer for now is
        /// <see cref="PublishedGame.Busy"/> when the lookup was still waiting for its turn, or
        /// <see cref="PublishedGame.Unavailable"/> when the feeds were asked and are too slow.
        /// </summary>
        public async Task<PublishedGame> LookupAsync(Guid gameId, Version version, TimeSpan patience) {
            Running running;
            var lookup = Start(gameId, version, out running);

            if (!lookup.IsCompleted) {
                var first = await Task.WhenAny(lookup, Task.Delay(patience)).ConfigureAwait(false);
                if (first != lookup) {
                    bool feeds;
                    lock (_lock) {
                        feeds = running != null && running.AtTheFeeds;
                        // A feed that keeps a lookup longer than a host can wait is in trouble.
                        if (feeds) _troubleUntil = _now() + TroubleLifetime;
                        else feeds = _troubleUntil > _now();
                    }

                    Report(feeds
                        ? $"The feeds did not answer about the published copy of {gameId} {version} within {patience.TotalSeconds:0.#}s."
                        : $"The lookup of the published copy of {gameId} {version} did not get its turn within {patience.TotalSeconds:0.#}s.", null);

                    return feeds ? PublishedGame.Unavailable : PublishedGame.Busy;
                }
            }

            return await lookup.ConfigureAwait(false);
        }

        /// <summary>
        /// The published copies of the other versions of a game that players may bring to a
        /// table of <paramref name="version"/>: those with the same first number, which is what
        /// a game server lets in. What the index holds is always in the answer. The feeds are
        /// asked which versions there are, and for those the index doesn't hold, but they are
        /// not waited for longer than <paramref name="patience"/>: what isn't known by then is
        /// left out, the lookups carry on, and the next table gets it.
        /// </summary>
        public async Task<PublishedVersions> LookupOtherVersionsAsync(Guid gameId, Version version, TimeSpan patience) {
            version = Normalize(version);

            var deadline = Task.Delay(patience > TimeSpan.Zero ? patience : TimeSpan.Zero);
            var candidates = new HashSet<Version>(_index.Versions(gameId));

            bool trouble;
            var listing = StartListing(gameId, out trouble);

            // Feeds that are in trouble are asked, and not waited for.
            if (!listing.IsCompleted && !trouble) await Task.WhenAny(listing, deadline).ConfigureAwait(false);
            if (listing.Status == TaskStatus.RanToCompletion && listing.Result != null) candidates.UnionWith(listing.Result);

            var lookups = new List<KeyValuePair<Version, Task<PublishedGame>>>();
            foreach (var candidate in candidates.Where(x => x.Major == version.Major && x != version)
                                                .OrderByDescending(x => x).Take(PublishedVersions.MaxVersions)) {
                Running running;
                lookups.Add(new KeyValuePair<Version, Task<PublishedGame>>(candidate, Start(gameId, candidate, out running)));
            }

            var all = Task.WhenAll(lookups.Select(x => x.Value));
            if (!all.IsCompleted) await Task.WhenAny(all, deadline).ConfigureAwait(false);

            return new PublishedVersions(lookups
                .Where(x => x.Value.Status == TaskStatus.RanToCompletion)
                .Select(x => new KeyValuePair<Version, PublishedGame>(x.Key, x.Value.Result)));
        }

        private Task<Version[]> StartListing(Guid gameId, out bool trouble) {
            lock (_lock) {
                trouble = _troubleUntil > _now();

                VersionList list;
                if (_versionLists.TryGetValue(gameId, out list)) {
                    if (list.Expires > _now()) return Task.FromResult(list.Versions);

                    _versionLists.Remove(gameId);
                }

                Task<Version[]> listing;
                if (_listing.TryGetValue(gameId, out listing)) return listing;

                listing = Task.Run(() => RunListing(gameId));
                _listing.Add(gameId, listing);

                return listing;
            }
        }

        /// <summary>
        /// Waits for a turn like any lookup, and then asks the sources which versions of the
        /// game they have. Null when a source could not be read.
        /// </summary>
        private async Task<Version[]> RunListing(Guid gameId) {
            try {
                await _turns.WaitAsync().ConfigureAwait(false);
                try {
                    return await Task.Run(() => List(gameId)).ConfigureAwait(false);
                } finally {
                    _turns.Release();
                }
            } catch (Exception ex) {
                Report($"Could not find out which versions of {gameId} are published.", ex);
                return null;
            } finally {
                lock (_lock) {
                    _listing.Remove(gameId);
                }
            }
        }

        private Version[] List(Guid gameId) {
            var versions = new HashSet<Version>();
            var failed = false;

            foreach (var source in _sources) {
                try {
                    foreach (var version in source.Versions(gameId) ?? Enumerable.Empty<Version>()) {
                        if (version != null) versions.Add(Normalize(version));
                    }
                } catch (Exception ex) {
                    failed = true;
                    Report($"Could not find out which versions of {gameId} are on {source.Name}.", ex);
                }
            }

            lock (_lock) {
                if (failed) {
                    _troubleUntil = _now() + TroubleLifetime;
                    return null;
                }

                _troubleUntil = DateTime.MinValue;

                if (_versionLists.Count >= MaxEntries && !_versionLists.ContainsKey(gameId)) _versionLists.Clear();
                _versionLists[gameId] = new VersionList { Versions = versions.ToArray(), Expires = _now() + VersionListLifetime };

                return _versionLists[gameId].Versions;
            }
        }

        private Task<PublishedGame> Start(Guid gameId, Version version, out Running running) {
            running = null;
            version = Normalize(version);

            var key = PublishedGameIndex.Key(gameId, version);

            PublishedGame known;
            if (_index.TryGet(gameId, version, out known)) return Task.FromResult(known);

            lock (_lock) {
                Entry entry;
                if (_entries.TryGetValue(key, out entry)) {
                    if (entry.Expires > _now()) return Task.FromResult(entry.Published);

                    _entries.Remove(key);
                }

                if (_running.TryGetValue(key, out running)) return running.Task;

                if (_running.Count >= _runningLookups + MaxWaitingLookups) {
                    Report($"Too many lookups are waiting, so the published copy of {gameId} {version} was not looked up.", null);
                    return Task.FromResult(_troubleUntil > _now() ? PublishedGame.Unavailable : PublishedGame.Busy);
                }

                // Started on a thread of its own, so it takes the lock to remove itself only
                // after it was added here.
                var started = running = new Running();
                started.Task = Task.Run(() => Run(started, key, gameId, version));
                _running.Add(key, started);

                return started.Task;
            }
        }

        /// <summary>
        /// Waits for a turn, and then asks the sources on a thread of its own. While it waits
        /// it holds no thread and no connection.
        /// </summary>
        private async Task<PublishedGame> Run(Running running, string key, Guid gameId, Version version) {
            try {
                await _turns.WaitAsync().ConfigureAwait(false);
                try {
                    running.AtTheFeeds = true;

                    return await Task.Run(() => Fetch(key, gameId, version)).ConfigureAwait(false);
                } finally {
                    _turns.Release();
                }
            } catch (Exception ex) {
                Report($"Could not look up the published copy of {gameId} {version}.", ex);
                return PublishedGame.Unavailable;
            } finally {
                lock (_lock) {
                    _running.Remove(key);
                }
            }
        }

        private PublishedGame Fetch(string key, Guid gameId, Version version) {
            var gameSeen = false;
            var failed = false;
            var unusable = false;
            PublishedGame found = null;

            foreach (var source in _sources) {
                try {
                    IEnumerable<KeyValuePair<string, Func<Stream>>> files;
                    if (!source.TryFind(gameId, version, out files)) continue;

                    gameSeen = true;

                    if (files == null) continue;

                    found = PublishedGame.Known(PublishedGame.HashPackage(files));
                    break;
                } catch (InvalidDataException ex) {
                    // The package is there, and it is not a game that can be checked against.
                    unusable = true;
                    Report($"The published copy of {gameId} {version} on {source.Name} can't be used.", ex);
                } catch (Exception ex) {
                    failed = true;
                    Report($"Could not get the published copy of {gameId} {version} from {source.Name}.", ex);
                }
            }

            lock (_lock) {
                // Every feed that was asked answered, so whatever trouble there was is over.
                if (!failed) _troubleUntil = DateTime.MinValue;
                else if (found == null) _troubleUntil = _now() + TroubleLifetime;
            }

            // Kept for good: this version is never looked up again.
            if (found != null) return _index.Add(gameId, version, found);

            // Not knowing is not the same as knowing there is nothing: say so, and ask again
            // next time.
            if (failed) return PublishedGame.Unavailable;

            lock (_lock) {
                return gameSeen && !unusable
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
