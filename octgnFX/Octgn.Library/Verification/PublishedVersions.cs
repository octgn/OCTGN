using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// The published copies of the other versions of the game a table plays. A player whose
    /// version of the game is not the table's is checked against the published copy of the
    /// version they have, so that players on different versions can share a table as they
    /// always could, and each of them is still known to run published game files.
    /// The hosting service hands it to the game server when it starts a table.
    /// </summary>
    public sealed class PublishedVersions
    {
        /// <summary>
        /// How many versions are handed to a game server at most. The newest are kept.
        /// </summary>
        public const int MaxVersions = 64;

        public static readonly PublishedVersions None = new PublishedVersions(null);

        private readonly SortedDictionary<Version, string> _fingerprints = new SortedDictionary<Version, string>();

        /// <param name="versions">Versions and their published copies. Only known copies are kept.</param>
        public PublishedVersions(IEnumerable<KeyValuePair<Version, PublishedGame>> versions) {
            if (versions == null) return;

            foreach (var version in versions) {
                if (version.Key == null || version.Value == null) continue;
                if (version.Value.Status != PublishedGameStatus.Known) continue;

                _fingerprints[PublishedGameCatalog.Normalize(version.Key)] = version.Value.Fingerprint;
            }

            while (_fingerprints.Count > MaxVersions) {
                _fingerprints.Remove(_fingerprints.Keys.First());
            }
        }

        public int Count => _fingerprints.Count;

        public IEnumerable<Version> Versions => _fingerprints.Keys;

        /// <summary>
        /// The fingerprint of the published copy of a version, when it is known.
        /// </summary>
        public bool TryGet(Version version, out string fingerprint) {
            fingerprint = null;
            if (version == null) return false;

            return _fingerprints.TryGetValue(PublishedGameCatalog.Normalize(version), out fingerprint);
        }

        /// <summary>
        /// The value to pass to the game server on its command line, or null when there is
        /// nothing to pass: every version with its fingerprint, as in
        /// 1.2.0.0=1:abc,1.3.0.0=1:def.
        /// </summary>
        public string ToArgument() {
            if (_fingerprints.Count == 0) return null;

            var text = new StringBuilder();
            foreach (var version in _fingerprints) {
                if (text.Length > 0) text.Append(',');
                text.Append(version.Key).Append('=').Append(version.Value);
            }

            return text.ToString();
        }

        /// <summary>
        /// Reads what <see cref="ToArgument"/> wrote. Nothing at all reads as <see cref="None"/>.
        /// </summary>
        /// <returns>False when the value is there but can't be read.</returns>
        public static bool TryParseArgument(string value, out PublishedVersions versions) {
            versions = None;

            if (string.IsNullOrWhiteSpace(value)) return true;

            var read = new List<KeyValuePair<Version, PublishedGame>>();

            foreach (var part in value.Trim().Split(',')) {
                var separator = part.IndexOf('=');
                if (separator <= 0) return false;

                Version version;
                if (!Version.TryParse(part.Substring(0, separator), out version)) return false;

                PublishedGame published;
                if (!PublishedGame.TryKnown(part.Substring(separator + 1), out published)) return false;

                read.Add(new KeyValuePair<Version, PublishedGame>(version, published));
            }

            versions = new PublishedVersions(read);

            return true;
        }

        public override string ToString() {
            return _fingerprints.Count == 0 ? "(none)" : string.Join(", ", _fingerprints.Keys);
        }
    }
}
