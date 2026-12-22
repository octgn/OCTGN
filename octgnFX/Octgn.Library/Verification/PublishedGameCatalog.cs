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
        /// Every game the source has, in every version: one entry per game and version.
        /// </summary>
        /// <exception cref="Exception">The source could not be read.</exception>
        IEnumerable<KeyValuePair<Guid, Version>> List();

        /// <summary>
        /// Looks for one version of a game.
        /// </summary>
        /// <param name="files">
        /// Every file of the package of that version: its path inside the package and a way to
        /// open it. Null when the source has the game, but not in that version.
        /// </param>
        /// <param name="preRelease">
        /// True when the package that was found is a pre-release of that version, such as
        /// 1.2.0-beta, so a final package with other files may still follow.
        /// </param>
        /// <returns>False when the source doesn't have the game in any version.</returns>
        /// <exception cref="Exception">The source could not be read.</exception>
        bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files, out bool preRelease);
    }

    /// <summary>
    /// Works out the published hash of game versions. A hash that was worked out is kept for
    /// good in a <see cref="PublishedGameIndex"/>, so a package is downloaded once. What each
    /// source has is read as one list and kept for a short while, so a game or a version that
    /// is not published is answered without asking the source about it. Only a few lookups
    /// run at a time, and the others wait their turn.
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
            // True while the lookup waits or runs in the line of the lookups no table waits for.
            public bool Background;
            // Cancelled when a table asks for a lookup that waits in that line. Never disposed:
            // it may be cancelled after the lookup has finished, and it holds nothing.
            public CancellationTokenSource Promoted;
        }

        private sealed class FeedList
        {
            public Dictionary<Guid, HashSet<Version>> Games;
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

        /// <summary>
        /// How many of the lookups no table waits for run at the same time. Those are the
        /// other versions of a game, which are looked up when a table of the game opens. They
        /// have a line of their own, so that they never take a turn from a table.
        /// </summary>
        public const int BackgroundLookups = 2;

        /// <summary>
        /// How many lookups no table waits for may wait for their turn.
        /// </summary>
        public const int MaxWaitingBackgroundLookups = 128;

        private readonly object _lock = new object();
        private readonly IPublishedGameSource[] _sources;
        private readonly Func<DateTime> _now;
        private readonly PublishedGameIndex _index;
        private readonly SemaphoreSlim _turns;
        private readonly SemaphoreSlim _backgroundTurns = new SemaphoreSlim(BackgroundLookups, BackgroundLookups);
        private readonly int _runningLookups;

        // Answers that are kept for a while and not for good: what turned out not to be
        // published although a source listed it, and what is only published as a pre-release.
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<string, Running> _running = new Dictionary<string, Running>(StringComparer.Ordinal);
        private int _backgroundRunning;
        // What each source has, for a while, and the reads of that which are running.
        private readonly FeedList[] _lists;
        private readonly Task<FeedList>[] _listing;
        // Until when the list of each source is not waited for: it could not be read, or
        // took too long. Each source counts for itself.
        private readonly DateTime[] _listTroubleUntil;
        // The read of a list that somebody waited for longer than a host can wait. Until it
        // ends, nobody else waits for it.
        private readonly Task<FeedList>[] _stuckListing;
        // When each host started lookups lately.
        private readonly Dictionary<string, Queue<DateTime>> _hostLookups = new Dictionary<string, Queue<DateTime>>(StringComparer.Ordinal);
        // Until when the feeds are taken to be in trouble: one failed, or took too long.
        private DateTime _troubleUntil = DateTime.MinValue;

        public PublishedGameCatalog(IEnumerable<IPublishedGameSource> sources, Func<DateTime> now = null,
                                    PublishedGameIndex index = null, int runningLookups = DefaultRunningLookups) {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (runningLookups < 1) throw new ArgumentOutOfRangeException(nameof(runningLookups));

            _sources = new List<IPublishedGameSource>(sources).ToArray();
            _lists = new FeedList[_sources.Length];
            _listing = new Task<FeedList>[_sources.Length];
            _listTroubleUntil = new DateTime[_sources.Length];
            _stuckListing = new Task<FeedList>[_sources.Length];
            _now = now ?? (() => DateTime.UtcNow);
            _index = index ?? new PublishedGameIndex();
            _runningLookups = runningLookups;
            _turns = new SemaphoreSlim(runningLookups, runningLookups);
        }

        /// <summary>
        /// How long the list of what a source has is trusted. Short, because a version that
        /// was published a moment ago is exactly what players host next. For that long, a
        /// game or a version the list doesn't have is answered without asking the source.
        /// </summary>
        public TimeSpan FeedListLifetime { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>
        /// How long "this version isn't published" is trusted when a source listed the version
        /// and then did not have it.
        /// </summary>
        public TimeSpan UnknownVersionLifetime { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// How long a package that can't be used as a game is not downloaded again.
        /// </summary>
        public TimeSpan NotPublishedLifetime { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// How long the hash of a pre-release package is used. It is not kept for good,
        /// because the final package of that version may have other files.
        /// </summary>
        public TimeSpan PreReleaseLifetime { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// How many new lookups one host may start within <see cref="HostLookupWindow"/>.
        /// A host over that is told to try again in a moment. Hosting a game the catalog
        /// already knows, or one the lists answer, starts no lookup and is never held back.
        /// </summary>
        public int HostLookupLimit { get; set; } = 5;

        /// <summary>
        /// The time <see cref="HostLookupLimit"/> counts over.
        /// </summary>
        public TimeSpan HostLookupWindow { get; set; } = TimeSpan.FromMinutes(1);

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
            return Start(gameId, version, out running, null, false).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Looks the game version up, but doesn't wait longer than <paramref name="patience"/>.
        /// When that runs out, the lookup carries on, so that the answer is there when the
        /// table is asked for again, and the answer for now is
        /// <see cref="PublishedGame.Busy"/> when the lookup was still waiting for its turn, or
        /// <see cref="PublishedGame.Unavailable"/> when the feeds were asked and are too slow.
        /// </summary>
        /// <param name="host">
        /// Who asks for the table, when that is known. One host can only start
        /// <see cref="HostLookupLimit"/> new lookups within <see cref="HostLookupWindow"/>;
        /// over that the answer is <see cref="PublishedGame.Busy"/>.
        /// </param>
        public async Task<PublishedGame> LookupAsync(Guid gameId, Version version, TimeSpan patience, string host = null) {
            Running running;
            var lookup = Start(gameId, version, out running, host, false);

            if (!lookup.IsCompleted) {
                var first = await Task.WhenAny(lookup, Task.Delay(patience)).ConfigureAwait(false);
                if (first != lookup) {
                    bool feeds;
                    lock (_lock) {
                        feeds = running != null && running.AtTheFeeds;
                        // A feed that keeps a lookup longer than a host can wait is in trouble.
                        if (feeds) {
                            _troubleUntil = _now() + TroubleLifetime;
                            TooSlow(_listing, true);
                        } else feeds = _troubleUntil > _now();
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
        /// a game server lets in. What the index holds is always in the answer. The lists of
        /// the sources say which other versions there are, and those the index doesn't hold are
        /// looked up, but nothing is waited for longer than <paramref name="patience"/>: what
        /// isn't known by then is left out, the lookups carry on, and the next table gets it.
        /// Each source counts for itself: one that can't be read takes nothing away from
        /// what the others have.
        /// </summary>
        public async Task<PublishedVersions> LookupOtherVersionsAsync(Guid gameId, Version version, TimeSpan patience) {
            version = Normalize(version);

            var deadline = Task.Delay(patience > TimeSpan.Zero ? patience : TimeSpan.Zero);
            var candidates = new HashSet<Version>(_index.Versions(gameId));

            // And what is known for a while only, which is a version that is out as a
            // pre-release: it stays one players may bring when the lists can't be read.
            lock (_lock) {
                var prefix = PublishedGameIndex.Key(gameId, new Version(0, 0, 0, 0));
                prefix = prefix.Substring(0, prefix.LastIndexOf(' ') + 1);

                foreach (var entry in _entries) {
                    if (entry.Value.Expires <= _now() || entry.Value.Published.Status != PublishedGameStatus.Known) continue;
                    if (!entry.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;

                    candidates.Add(Version.Parse(entry.Key.Substring(prefix.Length)));
                }
            }

            bool[] troubled, stuck;
            var lists = StartLists(out troubled, out stuck);

            // A feed that is in trouble is asked, and not waited for. That is all it changes:
            // the lists of the other feeds are waited for as always.
            var awaited = Task.WhenAll(lists.Where((x, i) => !troubled[i]));
            if (!awaited.IsCompleted) {
                await Task.WhenAny(awaited, deadline).ConfigureAwait(false);

                if (!awaited.IsCompleted) {
                    // The next tables don't wait with their other versions for a list that
                    // took this long. The lookup of a table's own version has more time than
                    // this, and still waits for it.
                    lock (_lock) {
                        TooSlow(lists, false);
                    }
                }
            }

            foreach (var list in lists) {
                HashSet<Version> versions;
                if (list.Status == TaskStatus.RanToCompletion && list.Result != null && list.Result.Games.TryGetValue(gameId, out versions)) {
                    candidates.UnionWith(versions);
                }
            }

            var lookups = new List<KeyValuePair<Version, Task<PublishedGame>>>();
            foreach (var candidate in candidates.Where(x => x.Major == version.Major && x != version)
                                                .OrderByDescending(x => x).Take(PublishedVersions.MaxVersions)) {
                Running running;
                lookups.Add(new KeyValuePair<Version, Task<PublishedGame>>(candidate, Start(gameId, candidate, out running, null, true)));
            }

            var all = Task.WhenAll(lookups.Select(x => x.Value));
            if (!all.IsCompleted) await Task.WhenAny(all, deadline).ConfigureAwait(false);

            return new PublishedVersions(lookups
                .Where(x => x.Value.Status == TaskStatus.RanToCompletion)
                .Select(x => new KeyValuePair<Version, PublishedGame>(x.Key, x.Value.Result)));
        }

        /// <summary>
        /// The list of each source: the one that is kept when it is fresh, and otherwise a
        /// read of the source, which everybody who asks meanwhile shares. A read answers null
        /// when the source could not be read, and it never fails.
        /// </summary>
        /// <param name="troubled">Which sources could not be read lately, or took too long.</param>
        /// <param name="stuck">Which of the reads has taken too long for somebody already.</param>
        private Task<FeedList>[] StartLists(out bool[] troubled, out bool[] stuck) {
            var lists = new Task<FeedList>[_sources.Length];
            troubled = new bool[_sources.Length];
            stuck = new bool[_sources.Length];

            lock (_lock) {
                for (var i = 0; i < _sources.Length; i++) {
                    stuck[i] = _listing[i] != null && _listing[i] == _stuckListing[i];
                    troubled[i] = stuck[i] || _listTroubleUntil[i] > _now();

                    var list = _lists[i];
                    if (list != null && list.Expires > _now()) {
                        lists[i] = Task.FromResult(list);
                        continue;
                    }

                    _lists[i] = null;

                    if (_listing[i] == null) {
                        // Started on a thread of its own, so it takes the lock to put its
                        // answer down only after it was noted here.
                        var source = i;
                        _listing[i] = Task.Run(() => ReadList(source));
                    }

                    lists[i] = _listing[i];
                }
            }

            return lists;
        }

        /// <summary>
        /// Notes which of these reads are still running: they took longer than somebody
        /// could wait. Called with the lock.
        /// </summary>
        /// <param name="forATable">
        /// Whether that was the lookup of a table's own version, which waits as long as a
        /// host can. Only then no later lookup waits for the read either: the other versions
        /// of a table are waited for much shorter, and a list that is too slow for them may
        /// well be in time for a table.
        /// </param>
        private void TooSlow(Task<FeedList>[] lists, bool forATable) {
            for (var i = 0; i < lists.Length; i++) {
                if (lists[i] == null || lists[i].IsCompleted || lists[i] != _listing[i]) continue;

                if (forATable) _stuckListing[i] = lists[i];
                _listTroubleUntil[i] = _now() + TroubleLifetime;
            }
        }

        private FeedList ReadList(int index) {
            var source = _sources[index];
            FeedList list = null;

            try {
                var games = new Dictionary<Guid, HashSet<Version>>();

                foreach (var entry in source.List() ?? Enumerable.Empty<KeyValuePair<Guid, Version>>()) {
                    if (entry.Value == null) continue;

                    HashSet<Version> versions;
                    if (!games.TryGetValue(entry.Key, out versions)) games.Add(entry.Key, versions = new HashSet<Version>());

                    versions.Add(Normalize(entry.Value));
                }

                list = new FeedList { Games = games };
            } catch (Exception ex) {
                Report($"Could not read which games are on {source.Name}.", ex);
            }

            lock (_lock) {
                _listing[index] = null;
                _stuckListing[index] = null;

                if (list == null) {
                    _troubleUntil = _now() + TroubleLifetime;
                    _listTroubleUntil[index] = _now() + TroubleLifetime;
                } else {
                    _listTroubleUntil[index] = DateTime.MinValue;
                    list.Expires = _now() + FeedListLifetime;
                    _lists[index] = list;
                }
            }

            return list;
        }

        /// <summary>
        /// What the lists say about a version that no source has. Null when they can't say:
        /// a list is missing or too old, or a source lists the version. Called with the lock.
        /// </summary>
        private PublishedGame FromLists(Guid gameId, Version version) {
            var gameSeen = false;

            for (var i = 0; i < _sources.Length; i++) {
                var list = _lists[i];
                if (list == null || list.Expires <= _now()) return null;

                HashSet<Version> versions;
                if (!list.Games.TryGetValue(gameId, out versions)) continue;

                gameSeen = true;

                if (versions.Contains(version)) return null;
            }

            return gameSeen ? PublishedGame.UnknownVersion : PublishedGame.None;
        }

        /// <summary>
        /// Whether this host may start one more lookup now. Called with the lock.
        /// </summary>
        private bool MayStart(string host) {
            var now = _now();

            Queue<DateTime> started;
            if (!_hostLookups.TryGetValue(host, out started)) {
                if (_hostLookups.Count >= MaxEntries) {
                    // Forget the hosts whose lookups are all too old to count.
                    foreach (var old in _hostLookups.Where(x => x.Value.Count == 0 || x.Value.Last() + HostLookupWindow <= now).Select(x => x.Key).ToArray()) {
                        _hostLookups.Remove(old);
                    }

                    if (_hostLookups.Count >= MaxEntries) _hostLookups.Clear();
                }

                _hostLookups.Add(host, started = new Queue<DateTime>());
            }

            while (started.Count > 0 && started.Peek() + HostLookupWindow <= now) started.Dequeue();

            if (started.Count >= HostLookupLimit) return false;

            started.Enqueue(now);

            return true;
        }

        private Task<PublishedGame> Start(Guid gameId, Version version, out Running running, string host, bool background) {
            running = null;
            version = Normalize(version);

            var key = PublishedGameIndex.Key(gameId, version);

            PublishedGame known;
            if (_index.TryGet(gameId, version, out known)) return Task.FromResult(known);

            CancellationTokenSource promoted = null;
            try {
                lock (_lock) {
                    // Once more, now that no lookup can finish in between: one that finished a
                    // moment ago has put its answer in the index and is no longer running.
                    if (_index.TryGet(gameId, version, out known)) return Task.FromResult(known);

                    Entry entry;
                    if (_entries.TryGetValue(key, out entry)) {
                        if (entry.Expires > _now()) return Task.FromResult(entry.Published);

                        _entries.Remove(key);
                    }

                    // Nothing to look up when no source lists the version.
                    var listed = FromLists(gameId, version);
                    if (listed != null) return Task.FromResult(listed);

                    var joins = _running.TryGetValue(key, out running);

                    // A lookup that is in the line of the tables already is simply waited for.
                    if (joins && (background || !running.Background)) return running.Task;

                    if (background) {
                        // Left out for now. The next table of the game asks again.
                        if (_backgroundRunning >= BackgroundLookups + MaxWaitingBackgroundLookups) return Task.FromResult(PublishedGame.Busy);
                    } else {
                        // One more for the line of the tables, whether it starts now or moves
                        // over from the other line: both take a place there, and both count
                        // for the host who asks.
                        if (_running.Count - _backgroundRunning >= _runningLookups + MaxWaitingLookups) {
                            Report($"Too many lookups are waiting, so the published copy of {gameId} {version} was not looked up.", null);
                            return Task.FromResult(_troubleUntil > _now() ? PublishedGame.Unavailable : PublishedGame.Busy);
                        }

                        if (host != null && !MayStart(host)) {
                            Report($"{host} started {HostLookupLimit} lookups within {HostLookupWindow.TotalSeconds:0.#}s, so the published copy of {gameId} {version} was not looked up.", null);

                            // Always to try again, also while the feeds are in trouble: the feeds
                            // were not asked about this version, so nothing says they don't have it.
                            return Task.FromResult(PublishedGame.Busy);
                        }
                    }

                    if (joins) {
                        // A table waits for it now, so it moves to the line of the tables.
                        running.Background = false;
                        _backgroundRunning--;
                        promoted = running.Promoted;

                        return running.Task;
                    }

                    // Started on a thread of its own, so it takes the lock to remove itself only
                    // after it was added here.
                    var started = running = new Running { Background = background };
                    if (background) {
                        started.Promoted = new CancellationTokenSource();
                        _backgroundRunning++;
                    }
                    started.Task = Task.Run(() => Run(started, key, gameId, version));
                    _running.Add(key, started);

                    return started.Task;
                }
            } finally {
                // Outside the lock, because this runs what the lookup does next.
                if (promoted != null) promoted.Cancel();
            }
        }

        /// <summary>
        /// Waits for a turn, and then asks the sources on a thread of its own. While it waits
        /// it holds no thread and no connection.
        /// </summary>
        private async Task<PublishedGame> Run(Running running, string key, Guid gameId, Version version) {
            SemaphoreSlim turn = null;
            try {
                turn = await TakeTurn(running).ConfigureAwait(false);

                running.AtTheFeeds = true;

                return await Task.Run(() => Fetch(key, gameId, version)).ConfigureAwait(false);
            } catch (Exception ex) {
                Report($"Could not look up the published copy of {gameId} {version}.", ex);
                return PublishedGame.Unavailable;
            } finally {
                if (turn != null) turn.Release();

                lock (_lock) {
                    _running.Remove(key);

                    if (running.Background) {
                        running.Background = false;
                        _backgroundRunning--;
                    }
                }
            }
        }

        /// <summary>
        /// A lookup no table waits for takes its turn in the line of its kind, until a table
        /// asks for it: then it waits with the tables.
        /// </summary>
        private async Task<SemaphoreSlim> TakeTurn(Running running) {
            if (running.Promoted != null) {
                var taken = false;
                try {
                    await _backgroundTurns.WaitAsync(running.Promoted.Token).ConfigureAwait(false);
                    taken = true;
                } catch (OperationCanceledException) {
                }

                if (taken) return _backgroundTurns;
            }

            await _turns.WaitAsync().ConfigureAwait(false);

            return _turns;
        }

        private PublishedGame Fetch(string key, Guid gameId, Version version) {
            var gameSeen = false;
            var failed = false;
            var unusable = false;
            var gone = false;
            var preRelease = false;
            PublishedGame found = null;

            bool[] troubled, stuck;
            var lists = StartLists(out troubled, out stuck);

            for (var i = 0; i < _sources.Length; i++) {
                var source = _sources[i];

                // Each source counts for itself: one that can't be read is asked again next
                // time, and takes nothing away from what another one answers. Nor does one
                // whose list hangs: that list is not waited for a second time.
                var list = stuck[i] ? null : lists[i].GetAwaiter().GetResult();
                if (list == null) {
                    failed = true;
                    continue;
                }

                HashSet<Version> versions;
                if (!list.Games.TryGetValue(gameId, out versions)) continue;

                gameSeen = true;

                if (!versions.Contains(version)) continue;

                try {
                    IEnumerable<KeyValuePair<string, Func<Stream>>> files;
                    bool pre;
                    if (!source.TryFind(gameId, version, out files, out pre) || files == null) {
                        // It was on the list, and it is gone.
                        gone = true;
                        continue;
                    }

                    found = PublishedGame.Known(PublishedGame.HashPackage(files));
                    preRelease = pre;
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

            if (found != null) {
                // Kept for good: this version is never looked up again.
                if (!preRelease) return _index.Add(gameId, version, found);

                // A pre-release is what players have until the final package is out, so it is
                // what they are checked against. It is only kept for a while: the final
                // package of the version may have other files, and takes over then.
                lock (_lock) {
                    return Remember(key, found, PreReleaseLifetime);
                }
            }

            // Not knowing is not the same as knowing there is nothing: say so, and ask again
            // next time.
            if (failed) return PublishedGame.Unavailable;

            lock (_lock) {
                // A package that can't be used is not downloaded for every table.
                if (unusable) return Remember(key, PublishedGame.None, NotPublishedLifetime);

                // Nor is a source asked every time for what it listed and did not have.
                if (gone) return Remember(key, PublishedGame.UnknownVersion, UnknownVersionLifetime);

                // The lists say so, and for as long as they are kept they say it again.
                return gameSeen ? PublishedGame.UnknownVersion : PublishedGame.None;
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
