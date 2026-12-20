namespace Octgn.Library.Verification
{
    /// <summary>
    /// The words players see about verification: one notice for the table, and a short badge
    /// with a longer explanation for each player whose files can't be vouched for.
    /// </summary>
    /// <remarks>
    /// Players read this, so it speaks of game files and versions, never of hashes or fingerprints.
    /// The wording always says what a player was compared with. When the comparison is with the
    /// host's copy, a difference doesn't show whose copy was changed, and the text says so.
    /// </remarks>
    public static class VerificationText
    {
        /// <summary>
        /// Why a table did not open: a file of the game was changed or removed between the
        /// moment the game was checked and the moment the file was loaded.
        /// </summary>
        public const string GameFilesChangedWhileLoading
            = "Some of this game's files were changed or removed while the table was opening. Close this table and join it again.";

        /// <summary>
        /// Why a table did not open: a file of the game could not be read when it was loaded,
        /// for instance because another program had it locked.
        /// </summary>
        public const string GameFilesUnreadableWhileLoading
            = "Some of this game's files could not be read while the table was opening. Close this table and join it again.";

        /// <summary>
        /// Why a table was not opened on a hosting service: the service was too busy to look the
        /// published version of the game up in time. The lookup carries on, so trying again helps.
        /// </summary>
        public const string PublishedVersionNotCheckedYet
            = "OCTGN could not check the published version of this game just now. Please try to host again in a moment.";

        /// <summary>
        /// The notice for the whole table, or null when there is nothing to say.
        /// </summary>
        public static string TableNotice(TableVerification mode) {
            switch (mode) {
                case TableVerification.Developer:
                    return "DEVELOPER MODE TABLE. The host is running OCTGN in developer mode. "
                        + "Game files are not verified at this table, and its scripts can be changed while you play.";
                case TableVerification.Host:
                    return "This game can't be checked against a published version, so each player's game files are compared with the host's copy instead. "
                        + "A difference is shown next to the player. It can't show whose copy was changed, the player's or the host's.";
                case TableVerification.Published:
                    return "Every player's game files are checked against the published version of the game they have.";
                default:
                    return null;
            }
        }

        /// <summary>
        /// A few words to show next to a player, or null when the player needs no mark.
        /// </summary>
        /// <param name="mode">How the table is verified.</param>
        /// <param name="tableFingerprint">What every player is compared with.</param>
        /// <param name="playerFingerprint">What the player reported, or null when the server hasn't said yet.</param>
        /// <param name="playerDevMode">Whether the player runs in developer mode.</param>
        /// <param name="isHost">Whether the player is the host of the table.</param>
        public static string PlayerBadge(TableVerification mode, string tableFingerprint, string playerFingerprint, bool playerDevMode, bool isHost) {
            if (playerFingerprint == null) return null;
            if (playerDevMode) return "Developer mode";

            switch (mode) {
                case TableVerification.Host:
                    if (ClientFingerprint.Matches(tableFingerprint, playerFingerprint)) return null;
                    return isHost ? "Files changed" : "Differs from host";
                case TableVerification.Published:
                    // The server lets nobody in whose files are not published ones. A player
                    // who differs from the table here has another version of the game, and was
                    // checked against the published copy of that version.
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// The full sentence behind <see cref="PlayerBadge"/>, or null when there is no badge.
        /// </summary>
        /// <param name="who">The player's name, or "You" for the local player.</param>
        /// <param name="isLocal">Whether the player is the one reading the text.</param>
        public static string PlayerDetail(TableVerification mode, string tableFingerprint, string playerFingerprint, bool playerDevMode, bool isHost, string who, bool isLocal) {
            if (PlayerBadge(mode, tableFingerprint, playerFingerprint, playerDevMode, isHost) == null) return null;

            var whose = isLocal ? "Your" : who + "'s";

            if (playerDevMode) {
                return isLocal
                    ? "You are running OCTGN in developer mode. Your game files are not verified, and the other players are told so."
                    : who + " is running OCTGN in developer mode. Their game files are not verified and can be changed while playing.";
            }

            if (isHost) {
                return isLocal
                    ? "Your game files are no longer the same as when you opened this table. The other players are compared with the files you had then."
                    : "The host's game files are no longer the same as when the table opened. Players are compared with the files the host had then.";
            }

            return whose + " game files are not the same as the host's copy. "
                + "This was compared with the host's files, not with a published version of the game, so it doesn't show whose copy was changed.";
        }
    }
}
