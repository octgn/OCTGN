using System;
using System.Text;

namespace Octgn.Online.Hosting
{
    /// <summary>
    /// Builds the command line options of a game server. The room name, the password and the
    /// other values come from whoever hosts the table, so each of them has to reach the server
    /// as the value of its own option and as nothing else, whatever characters it holds.
    /// </summary>
    public static class ServerArguments
    {
        /// <summary>
        /// One option with its value, such as -name="My table", as it is written on the
        /// command line. Joined with spaces, the options read back as they were given.
        /// </summary>
        public static string Option(string name, string value) {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("An option needs a name.", nameof(name));

            return "-" + name + "=" + Quote(SingleLine(value));
        }

        /// <summary>
        /// The value in quotes, written so that Windows reads it back as one piece: a quote in
        /// the value is escaped, and so are the backslashes in front of a quote.
        /// </summary>
        public static string Quote(string value) {
            value = value ?? string.Empty;

            var quoted = new StringBuilder(value.Length + 2);
            quoted.Append('"');

            var backslashes = 0;
            foreach (var c in value) {
                if (c == '\\') {
                    backslashes++;
                    continue;
                }

                if (c == '"') {
                    // The backslashes in front of a quote count as escapes, so each is doubled,
                    // and one more escapes the quote itself.
                    quoted.Append('\\', backslashes * 2 + 1);
                } else {
                    quoted.Append('\\', backslashes);
                }

                quoted.Append(c);
                backslashes = 0;
            }

            // The same for the backslashes in front of the closing quote.
            quoted.Append('\\', backslashes * 2);
            quoted.Append('"');

            return quoted.ToString();
        }

        /// <summary>
        /// The value with every line break and other control character turned into a space.
        /// Start requests are handed over one option per line, so a line break in a value
        /// would start an option of its own.
        /// </summary>
        public static string SingleLine(string value) {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            StringBuilder changed = null;
            for (var i = 0; i < value.Length; i++) {
                if (!BreaksLine(value[i])) continue;

                if (changed == null) changed = new StringBuilder(value);
                changed[i] = ' ';
            }

            return changed == null ? value : changed.ToString();
        }

        /// <summary>
        /// Whether the value reaches the server as it is: it has no line break and no other
        /// control character, which <see cref="SingleLine"/> would turn into a space. A
        /// password has to pass this, or the server would know another password than the
        /// one the players type.
        /// </summary>
        public static bool IsSingleLine(string value) {
            if (string.IsNullOrEmpty(value)) return true;

            foreach (var c in value) {
                if (BreaksLine(c)) return false;
            }

            return true;
        }

        private static bool BreaksLine(char c) {
            return char.IsControl(c) || c == '\u2028' || c == '\u2029';
        }
    }
}
