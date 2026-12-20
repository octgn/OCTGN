using System;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// How the files at a table are verified. The server fixes it when the table opens, and it
    /// doesn't change afterwards.
    /// </summary>
    public enum TableVerification : byte
    {
        /// <summary>The server hasn't said, either because nobody has joined yet or because it is too old to verify anything.</summary>
        Unknown = 0,
        /// <summary>Every player must match the hash of the published game. A player who doesn't is refused.</summary>
        Published = 1,
        /// <summary>There is no published hash to check against, so players are compared with the host's copy. Nobody is refused.</summary>
        Host = 2,
        /// <summary>The host runs in developer mode. Nothing is compared.</summary>
        Developer = 3,
    }

    /// <summary>
    /// What a client reports about its copy of the game before it says Hello: the game hash,
    /// the format of that hash, and whether the client runs in developer mode.
    /// </summary>
    public sealed class ClientFingerprint
    {
        private const int MaxFormatLength = 8;
        private const int HashLength = 64;

        /// <summary>The version of the hashing rules, see <see cref="GameManifest.CurrentFormat"/>.</summary>
        public string Format { get; }

        /// <summary>The game hash as lowercase hex, or empty when the client couldn't work one out.</summary>
        public string Hash { get; }

        public bool DevMode { get; }

        /// <summary>
        /// The format and the hash as one string. Two copies of a game are the same exactly when
        /// their values are equal and not empty. It is empty when there is no hash.
        /// </summary>
        public string Value { get; }

        private ClientFingerprint(string format, string hash, bool devMode) {
            Format = format;
            Hash = hash;
            DevMode = devMode;
            Value = Combine(format, hash);
        }

        /// <summary>
        /// Joins a format and a hash the way <see cref="Value"/> does.
        /// </summary>
        public static string Combine(string format, string hash) {
            if (string.IsNullOrEmpty(hash)) return string.Empty;

            return format + ":" + hash;
        }

        /// <summary>
        /// Checks what a client sent. The values come off the network and are passed on to every
        /// other player, so anything that isn't a short format name and a SHA-256 in lowercase
        /// hex (or no hash at all) is turned down.
        /// </summary>
        public static bool TryCreate(string format, string hash, bool devMode, out ClientFingerprint fingerprint) {
            fingerprint = null;

            if (string.IsNullOrEmpty(format) || format.Length > MaxFormatLength) return false;
            foreach (var c in format) {
                if (!IsLowerAlphaNumeric(c)) return false;
            }

            if (hash == null) return false;
            if (hash.Length != 0 && hash.Length != HashLength) return false;
            foreach (var c in hash) {
                if (!IsLowerHex(c)) return false;
            }

            fingerprint = new ClientFingerprint(format, hash, devMode);

            return true;
        }

        /// <summary>
        /// True when a player's files are known to be the same as the table's. An empty value on
        /// either side is never a match.
        /// </summary>
        public static bool Matches(string tableFingerprint, string playerFingerprint) {
            if (string.IsNullOrEmpty(tableFingerprint) || string.IsNullOrEmpty(playerFingerprint)) return false;

            return string.Equals(tableFingerprint, playerFingerprint, StringComparison.Ordinal);
        }

        public override string ToString() {
            return (Value.Length == 0 ? "(no hash)" : Value) + (DevMode ? " dev" : string.Empty);
        }

        private static bool IsLowerAlphaNumeric(char c) {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z');
        }

        private static bool IsLowerHex(char c) {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
        }
    }
}
