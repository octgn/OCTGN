using System.IO;

using Octgn.Library.Exceptions;
using Octgn.Library.Verification;

namespace Octgn.DataNew
{
    /// <summary>
    /// Opens a game file for the serializer that parses it: the verified copy when the game
    /// was verified, the file as it is otherwise. See <see cref="GameSnapshot"/>.
    /// </summary>
    internal static class VerifiedGameFile
    {
        /// <exception cref="UserMessageException">
        /// The file was changed or removed after the game was verified. The file database skips
        /// a file it can't load and carries on, but it lets this exception through. A table
        /// must not open with less than the game it reported, so this stops the table opening.
        /// </exception>
        public static Stream OpenRead(string fileName) {
            try {
                return GameSnapshot.OpenRead(fileName);
            } catch (InvalidDataException ex) {
                throw new UserMessageException(UserMessageExceptionMode.Blocking, VerificationText.GameFilesChangedWhileLoading, ex);
            }
        }
    }
}
