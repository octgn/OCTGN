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

            var catalog = new PublishedGameCatalog(feeds.Select(feed => new NuGetPublishedGameSource(feed)).ToArray());
            catalog.Problem += (message, exception) => Log.Warn(message, exception);

            return catalog;
        }

        /// <summary>
        /// Asks every feed one question in the background, so that the slow first connection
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
        /// What the game server should be told about the game a table is requested for. This
        /// never fails: when nothing can be found out, the answer is that nothing is known.
        /// </summary>
        public static async Task<PublishedGame> Lookup(HostedGame game) {
            try {
                Version version;
                if (!Version.TryParse(game.GameVersion, out version)) return PublishedGame.None;

                var patience = TimeSpan.FromSeconds(AppConfig.Instance.PublishedGameLookupSeconds);

                var published = await _catalog.Value.LookupAsync(game.GameId, version, patience);

                Log.Info($"Published copy of {game.GameName} ({game.GameId}) {version}: {published}");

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

        public bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files) {
            files = null;

            // A game package has the id of the game as its package id.
            var packages = _repository.FindPackagesById(gameId.ToString()).ToArray();
            if (packages.Length == 0) return false;

            var wanted = PublishedGameCatalog.Normalize(version);
            var package = packages.FirstOrDefault(x => PublishedGameCatalog.Normalize(x.Version.Version) == wanted);

            if (package != null) {
                files = package.GetFiles()
                    .Select(file => new KeyValuePair<string, Func<Stream>>(file.Path, file.GetStream))
                    .ToArray();
            }

            return true;
        }
    }
}
