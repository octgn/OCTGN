using System;
using System.Collections.Generic;
using System.IO;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// What a hosting service found out about the published copy of the game version a table plays.
    /// </summary>
    public enum PublishedGameStatus
    {
        /// <summary>
        /// Nothing to check against: the game isn't on a feed the service reads, or there is no
        /// hosting service at all, as in a LAN game.
        /// </summary>
        None = 0,
        /// <summary>The published package of this version was found and hashed.</summary>
        Known = 1,
        /// <summary>The game is published, but not in this version.</summary>
        UnknownVersion = 2,
        /// <summary>
        /// It could not be found out whether there is a published copy: a feed could not be
        /// read, or did not answer in time. This is not an answer about the game, so it is
        /// never remembered and never handed to a game server.
        /// </summary>
        Unavailable = 3,
        /// <summary>
        /// The feeds have not been asked yet: other lookups are running, and this one is still
        /// waiting for its turn. Asking again in a moment gets the answer. Never remembered and
        /// never handed to a game server either.
        /// </summary>
        Busy = 4,
    }

    /// <summary>
    /// The published copy of one version of a game, as far as the hosting service could work it
    /// out. The hosting service hands it to the game server when it starts a table.
    /// </summary>
    public sealed class PublishedGame
    {
        /// <summary>
        /// The command line value that stands for <see cref="PublishedGameStatus.UnknownVersion"/>.
        /// </summary>
        public const string UnknownVersionArgument = "unknown";

        public static readonly PublishedGame None = new PublishedGame(PublishedGameStatus.None, string.Empty);

        public static readonly PublishedGame UnknownVersion = new PublishedGame(PublishedGameStatus.UnknownVersion, string.Empty);

        public static readonly PublishedGame Unavailable = new PublishedGame(PublishedGameStatus.Unavailable, string.Empty);

        public static readonly PublishedGame Busy = new PublishedGame(PublishedGameStatus.Busy, string.Empty);

        private PublishedGame(PublishedGameStatus status, string fingerprint) {
            Status = status;
            Fingerprint = fingerprint;
        }

        public PublishedGameStatus Status { get; }

        /// <summary>
        /// The fingerprint every player must report, in the form of <see cref="ClientFingerprint.Value"/>.
        /// Empty unless <see cref="Status"/> is <see cref="PublishedGameStatus.Known"/>.
        /// </summary>
        public string Fingerprint { get; }

        public static PublishedGame Known(GameManifest manifest) {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));

            return new PublishedGame(PublishedGameStatus.Known, ClientFingerprint.Combine(GameManifest.CurrentFormat, manifest.Hash));
        }

        /// <summary>
        /// A published copy whose fingerprint was worked out earlier and written down, in the
        /// form <see cref="Fingerprint"/> has.
        /// </summary>
        /// <returns>False when the value is not a fingerprint.</returns>
        public static bool TryKnown(string fingerprint, out PublishedGame published) {
            return TryParseArgument(fingerprint, out published) && published.Status == PublishedGameStatus.Known;
        }

        /// <summary>
        /// The value to pass to the game server on its command line, or null when there is nothing to pass.
        /// </summary>
        public string ToArgument() {
            switch (Status) {
                case PublishedGameStatus.Known:
                    return Fingerprint;
                case PublishedGameStatus.UnknownVersion:
                    return UnknownVersionArgument;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Reads what <see cref="ToArgument"/> wrote. Nothing at all reads as <see cref="None"/>.
        /// </summary>
        /// <returns>False when the value is there but can't be read.</returns>
        public static bool TryParseArgument(string value, out PublishedGame published) {
            published = None;

            if (string.IsNullOrWhiteSpace(value)) return true;

            value = value.Trim();

            if (value == UnknownVersionArgument) {
                published = UnknownVersion;
                return true;
            }

            var separator = value.IndexOf(':');
            if (separator <= 0) return false;

            ClientFingerprint fingerprint;
            if (!ClientFingerprint.TryCreate(value.Substring(0, separator), value.Substring(separator + 1), false, out fingerprint)) return false;
            if (fingerprint.Value.Length == 0) return false;

            published = new PublishedGame(PublishedGameStatus.Known, fingerprint.Value);

            return true;
        }

        /// <summary>
        /// Hashes a published game package the way a client hashes the game it installed from
        /// that package: the files under "def" are what ends up in the game folder.
        /// </summary>
        /// <param name="packageFiles">Every file of the package: its path inside the package, and a way to open it.</param>
        /// <exception cref="InvalidDataException">The package holds no game definition, or the same file twice.</exception>
        public static GameManifest HashPackage(IEnumerable<KeyValuePair<string, Func<Stream>>> packageFiles) {
            if (packageFiles == null) throw new ArgumentNullException(nameof(packageFiles));

            const string definitionFolder = "def/";

            var hashes = new List<KeyValuePair<string, string>>();
            var hasDefinition = false;

            foreach (var file in packageFiles) {
                if (file.Key == null) continue;

                var packagePath = GameManifest.CanonicalPath(file.Key);
                if (!packagePath.StartsWith(definitionFolder, StringComparison.Ordinal)) continue;

                var path = packagePath.Substring(definitionFolder.Length);
                if (!GameManifest.IsCovered(path)) continue;

                using (var stream = file.Value()) {
                    hashes.Add(new KeyValuePair<string, string>(path, GameManifest.HashStream(stream)));
                }

                if (path == "definition.xml") hasDefinition = true;
            }

            if (!hasDefinition) throw new InvalidDataException("The package has no game definition.");

            return GameManifest.Create(hashes);
        }

        public override string ToString() {
            return Status == PublishedGameStatus.Known ? Fingerprint : Status.ToString();
        }
    }
}
