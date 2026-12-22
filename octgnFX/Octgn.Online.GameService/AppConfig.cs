/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */
using System.Configuration;
using System.Linq;

namespace Octgn.Online.GameService
{
    public class AppConfig
    {
        #region Singleton

        internal static AppConfig SingletonContext { get; set; }

        private static readonly object AppConfigSingletonLocker = new object();

        public static AppConfig Instance {
            get {
                if (SingletonContext == null) {
                    lock (AppConfigSingletonLocker) {
                        if (SingletonContext == null) {
                            SingletonContext = new AppConfig();
                        }
                    }
                }
                return SingletonContext;
            }
        }

        #endregion Singleton

        public string ComUrl => ConfigurationManager.AppSettings[nameof(ComUrl)];
        public string ComUsername => ConfigurationManager.AppSettings[nameof(ComUsername)];
        public string ComPassword => ConfigurationManager.AppSettings[nameof(ComPassword)];
        public string ComDeviceId => ConfigurationManager.AppSettings[nameof(ComDeviceId)];
        public int GameBroadcastPort => int.Parse(ConfigurationManager.AppSettings[nameof(GameBroadcastPort)]);
        public string ApiKey => ConfigurationManager.AppSettings[nameof(ApiKey)];
        public string ApiUrl => ConfigurationManager.AppSettings[nameof(ApiUrl)];
        public string HostName => ConfigurationManager.AppSettings[nameof(HostName)];

        /// <summary>
        /// The package feeds whose games count as published, separated by ';'. Tables of a game
        /// found there are checked against the published package. With an empty value no feed is
        /// asked. The versions that are in the index already are still checked.
        /// </summary>
        public string[] PublishedGameFeeds {
            get {
                var value = ConfigurationManager.AppSettings[nameof(PublishedGameFeeds)]
                    ?? "https://www.myget.org/F/octgngames/;https://www.myget.org/F/octgngamedirectory/";

                return value.Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim())
                    .Where(x => x.Length > 0)
                    .ToArray();
            }
        }

        /// <summary>
        /// What to do with a table for a version that isn't on a feed, of a game that is. False,
        /// the default: the table opens, and players are compared with the host's copy, as for a
        /// game that isn't published at all. True: only a developer mode host can open it.
        /// </summary>
        public bool RefuseUnpublishedVersions {
            get {
                bool refuse;
                return bool.TryParse(ConfigurationManager.AppSettings[nameof(RefuseUnpublishedVersions)], out refuse) && refuse;
            }
        }

        /// <summary>
        /// How long a host waits for the published package to be looked up. When that is not
        /// enough the table is not started and the host is asked to try again, while the lookup
        /// carries on. A host's OCTGN gives up on its request after 20 seconds, and the table
        /// has up to 6 seconds to start after the lookup, so the two together have to stay
        /// below that.
        /// </summary>
        public double PublishedGameLookupSeconds {
            get {
                double seconds;
                return double.TryParse(ConfigurationManager.AppSettings[nameof(PublishedGameLookupSeconds)],
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out seconds) && seconds >= 0
                    ? seconds
                    : 10;
            }
        }

        /// <summary>
        /// The file that keeps what was worked out about published games, for good: one line
        /// for each game version with the game id, the version and the result. A version that
        /// is in it is never looked up on a feed again. To have one looked up again, remove
        /// its line and restart the service.
        /// </summary>
        public string PublishedGameIndexFile {
            get {
                var value = ConfigurationManager.AppSettings[nameof(PublishedGameIndexFile)];
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();

                return System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                    "Octgn", "GameService", "published-games.txt");
            }
        }
    }
}