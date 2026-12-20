using System;

namespace Octgn.Library.Verification
{
    /// <summary>
    /// The rule for the scripts a game definition declares: a script is a Python file inside
    /// the game's own folder. Those are the files the game hash covers, so a script that
    /// follows the rule is always one that was verified.
    /// </summary>
    /// <remarks>
    /// The rule is the same everywhere: at a table, in developer mode and when a game is
    /// packaged. A game developer then can't build something that works for them and stops
    /// working for the players.
    /// </remarks>
    public static class DeclaredScript
    {
        /// <summary>
        /// The rule in words, to end a sentence about a script that was not used. Players and
        /// game developers read this.
        /// </summary>
        public const string Rule = "scripts must be .py files inside the game's folder";

        /// <summary>
        /// Whether a game may declare a script at this path, as the definition writes it:
        /// relative to the game folder, with either kind of slash.
        /// </summary>
        public static bool IsAllowed(string declaredPath) {
            if (string.IsNullOrWhiteSpace(declaredPath)) return false;

            foreach (var c in declaredPath) {
                // A drive, or a character no file name has.
                if (c == ':' || c < ' ') return false;
            }

            // A slash in front has always meant the game folder.
            var path = declaredPath.Replace('\\', '/').TrimStart('/');
            if (!path.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) return false;

            foreach (var name in path.Split('/')) {
                if (name.Length == 0 || name == ".") continue;

                // ".." leaves the folder. Windows drops dots and spaces from the end of a
                // name, so "...", ".. " and the like could come to the same thing.
                var last = name[name.Length - 1];
                if (last == '.' || last == ' ') return false;
            }

            return true;
        }
    }
}
