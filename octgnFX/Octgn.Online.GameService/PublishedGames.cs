/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using log4net;
using NuGet;
using Octgn.Library.Verification;
using Octgn.Online.Hosting;

namespace Octgn.Online.GameService
{
    /// <summary>
    /// Finds out what the published copy of a game looks like before a table is started for it,
    /// so that the game server can check every player against it.
    /// </summary>
    public static class PublishedGames
    {
        private static ILog Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly Lazy<PublishedGameCatalog> _catalog = new Lazy<PublishedGameCatalog>(CreateCatalog);

        private static PublishedGameCatalog CreateCatalog() {
            var feeds = AppConfig.Instance.PublishedGameFeeds;

            Log.Info($"Published games are read from: {string.Join(", ", feeds)}");

            // What was worked out once is kept for good, so each package is downloaded once.
            var index = new PublishedGameIndex(AppConfig.Instance.PublishedGameIndexFile);
            index.Problem += (message, exception) => Log.Warn(message, exception);

            Log.Info($"Published games that were looked up are kept in {AppConfig.Instance.PublishedGameIndexFile} ({index.Count} so far)");

            var catalog = new PublishedGameCatalog(feeds.Select(feed => new NuGetPublishedGameSource(feed)).ToArray(), null, index);
            catalog.Problem += (message, exception) => Log.Warn(message, exception);

            return catalog;
        }

        /// <summary>
        /// Reads the list of every feed in the background, so that the slow first connection
        /// to a feed is paid for when the service starts and not by the first host.
        /// </summary>
        public static void WarmUp() {
            Task.Run(() => {
                try {
                    _catalog.Value.Lookup(Guid.Empty, new Version(0, 0));
                } catch (Exception ex) {
                    Log.Warn(nameof(WarmUp), ex);
                }
            });
        }

        /// <summary>
        /// What the game server should be told about the game a table is requested for.
        /// The answer is <see cref="PublishedGame.Busy"/> when the lookup was still waiting for
        /// its turn after the time a host can wait. The table must not be opened then: it would
        /// be a table whose players are not checked against the published game only because
        /// the service was busy. The lookup carries on, and what it finds is kept, so the
        /// host's next try is answered at once.
        /// When the feeds can't be reached, or don't answer in time, the answer is
        /// <see cref="PublishedGame.None"/>: the table opens, and its players are compared
        /// with the host. A feed that is down must not keep people from playing. Nothing is
        /// remembered then, so the next table of that game asks the feeds again.
        /// This never throws. A fault of the service itself (its settings can't be read, say)
        /// is logged and answered with <see cref="PublishedGame.None"/> as well.
        /// </summary>
        public static async Task<PublishedGame> Lookup(HostedGame game) {
            return (await LookupTable(game)).Game;
        }

        // The longest a host waits for the other versions of the game, which most tables
        // never need. It is taken out of the time the host waits for the lookup as a whole.
        private static readonly TimeSpan OtherVersionsPatience = TimeSpan.FromSeconds(3);

        /// <summary>
        /// <see cref="Lookup"/>, and with it the published copies of the other versions of the
        /// game that players may bring to the table. Those are only looked for when the table
        /// is checked against the published game, and a table never fails to open over them:
        /// what isn't known in time is left out, and a player with such a version is told to
        /// update or to ask for a new table.
        /// </summary>
        public static async Task<PublishedTable> LookupTable(HostedGame game) {
            var started = DateTime.UtcNow;
            var patience = TimeSpan.FromSeconds(AppConfig.Instance.PublishedGameLookupSeconds);

            var published = await LookupGame(game, patience);

            if (published.Status != PublishedGameStatus.Known) return new PublishedTable(published, PublishedVersions.None);

            try {
                var left = patience - (DateTime.UtcNow - started);
                if (left > OtherVersionsPatience) left = OtherVersionsPatience;

                var others = await _catalog.Value.LookupOtherVersionsAsync(game.GameId, Version.Parse(game.GameVersion), left);

                Log.Info($"Other published versions of {game.GameName} ({game.GameId}): {others}");

                return new PublishedTable(published, others);
            } catch (Exception ex) {
                Log.Error($"{nameof(LookupTable)}: {game.GameId} {game.GameVersion}", ex);

                return new PublishedTable(published, PublishedVersions.None);
            }
        }

        private static async Task<PublishedGame> LookupGame(HostedGame game, TimeSpan patience) {
            try {
                Version version;
                if (!Version.TryParse(game.GameVersion, out version)) return PublishedGame.None;

                // Whoever asks is named, so that one host can't fill the line of lookups.
                var published = await _catalog.Value.LookupAsync(game.GameId, version, patience, game.HostUser?.Id);

                Log.Info($"Published copy of {game.GameName} ({game.GameId}) {version}: {published}");

                if (published.Status == PublishedGameStatus.Unavailable) {
                    // The feeds are down or too slow. The table opens with host comparison.
                    return PublishedGame.None;
                }

                if (published.Status == PublishedGameStatus.UnknownVersion && !AppConfig.Instance.RefuseUnpublishedVersions) {
                    // The game is published, this version of it isn't. Unless the service is set
                    // up to refuse that, it is treated like a game nothing is known about.
                    return PublishedGame.None;
                }

                return published;
            } catch (Exception ex) {
                Log.Error($"{nameof(Lookup)}: {game.GameId} {game.GameVersion}", ex);

                return PublishedGame.None;
            }
        }
    }

    /// <summary>
    /// What a game server is told when a table is started: the published copy of the version
    /// the table plays, and those of the other versions players may have.
    /// </summary>
    public sealed class PublishedTable
    {
        public PublishedTable(PublishedGame game, PublishedVersions otherVersions) {
            Game = game ?? throw new ArgumentNullException(nameof(game));
            OtherVersions = otherVersions ?? PublishedVersions.None;
        }

        public PublishedGame Game { get; }

        public PublishedVersions OtherVersions { get; }
    }

    /// <summary>
    /// A table was not opened because the lookup of the published copy of its game was still
    /// waiting for its turn. <see cref="Exception.Message"/> is written for the host to read.
    /// </summary>
    public sealed class PublishedGameNotCheckedException : Exception
    {
        public PublishedGameNotCheckedException()
            : base(VerificationText.PublishedVersionNotCheckedYet) {
        }
    }

    /// <summary>
    /// A NuGet feed of game packages, the same kind the OCTGN client installs games from.
    /// </summary>
    public sealed class NuGetPublishedGameSource : IPublishedGameSource
    {
        // Kept for the life of the service, like the one in SasUpdater.
        private readonly IPackageRepository _repository;

        public NuGetPublishedGameSource(string feedUrl) {
            Name = feedUrl;
            _repository = PackageRepositoryFactory.Default.CreateRepository(feedUrl);
        }

        public string Name { get; }

        public bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files, out bool preRelease) {
            files = null;
            preRelease = false;

            // A game package has the id of the game as its package id.
            var packages = _repository.FindPackagesById(gameId.ToString()).ToArray();
            if (packages.Length == 0) return false;

            var package = Pick(packages, version);

            if (package != null) {
                preRelease = !string.IsNullOrEmpty(package.Version.SpecialVersion);
                files = package.GetFiles()
                    .Select(file => new KeyValuePair<string, Func<Stream>>(file.Path, file.GetStream))
                    .ToArray();
            }

            return true;
        }

        /// <summary>
        /// The package players have when they have this version of the game. A feed can hold
        /// a version more than once: as pre-releases (1.2.0-beta) and as the final package
        /// (1.2.0). OCTGN installs the newest package of a game, and of those the final one
        /// is the newest, then the pre-releases by their names. So is this pick.
        /// </summary>
        public static IPackage Pick(IEnumerable<IPackage> packages, Version version) {
            var wanted = PublishedGameCatalog.Normalize(version);

            return packages
                .Where(x => PublishedGameCatalog.Normalize(x.Version.Version) == wanted)
                .OrderByDescending(x => x.Version)
                .FirstOrDefault();
        }

        /// <summary>
        /// Everything on the feed, read the way the OCTGN client reads a feed to show its
        /// games. A package whose id is not the id of a game is left out.
        /// </summary>
        public IEnumerable<KeyValuePair<Guid, Version>> List() {
            var games = new List<KeyValuePair<Guid, Version>>();

            foreach (var package in _repository.GetPackages().ToArray()) {
                Guid gameId;
                if (Guid.TryParse(package.Id, out gameId)) games.Add(new KeyValuePair<Guid, Version>(gameId, package.Version.Version));
            }

            return games;
        }
    }
}
