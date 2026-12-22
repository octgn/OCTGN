using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using Octgn.Communication;
using Octgn.Library;
using Octgn.Online.Hosting;
using Octgn.StandAloneServer;

namespace Octgn.Test.Server
{
    /// <summary>
    /// The room name, the password and the other values a host types end up on the command
    /// line of the game server. Whatever they hold, they must stay the value of their own
    /// option, and must not hide the options that follow them.
    /// </summary>
    [TestFixture]
    public class ServerArgumentsTests
    {
        private const string Published = "1:0123456789abcdef";

        private static readonly string[] Values = {
            "My table",
            "",
            "plain",
            "say \"hi\"",
            "ends with a backslash\\",
            "ends with two\\\\",
            "two before a quote \\\\\" and after",
            "\\\"",
            "x\" -published=unknown -- \"",
            "x\" -password=secret \"",
            "\" -- \"",
            "--",
            "-published=unknown",
            "-- -published=unknown",
            "tab\there",
            "line one\r\n-published=unknown\n--",
            "@file /slash per%cent% caret^ and & | more",
            "a=b:c"
        };

        [TestCaseSource(nameof(Values))]
        public void AnOption_ReadsBackAsOneOptionWithItsValue(string value) {
            var line = "-id=1 " + ServerArguments.Option("name", value) + " -published=" + Published;

            CollectionAssert.AreEqual(
                new[] { "-id=1", "-name=" + ServerArguments.SingleLine(value), "-published=" + Published },
                SplitByTheWindowsRules(line));
        }

        [TestCaseSource(nameof(Values))]
        public void AnOption_ReadsBackAsOneOptionWithItsValue_ByWindowsItself(string value) {
            Assume.That(Path.DirectorySeparatorChar == '\\', "Needs Windows.");
            var line = "-id=1 " + ServerArguments.Option("name", value) + " -published=" + Published;

            CollectionAssert.AreEqual(
                new[] { "-id=1", "-name=" + ServerArguments.SingleLine(value), "-published=" + Published },
                SplitByWindows(line));
        }

        [TestCaseSource(nameof(Values))]
        public void WhateverTheHostTypes_TheServerStillGetsEveryOption(string value) {
            var game = new HostedGame {
                Id = Guid.NewGuid(),
                GameId = Guid.NewGuid(),
                GameVersion = "1.2.3.4",
                Name = value,
                GameName = value,
                HostUser = new User("host-id", value),
                HostAddress = "127.0.0.1:1234",
                Password = value,
                GameIconUrl = "http://example.invalid/icon.png?a=" + value,
                Spectators = true
            };

            // The way a hosted table starts: the hosting service writes one option per line,
            // with the published copy last, and the launcher joins the lines with spaces.
            var written = HostedGameProcess.CreateArguments(game, 21234, false)
                .Concat(new[] { "-published=" + Published })
                .ToArray();
            var lines = new List<string>();
            using (var reader = new StringReader(string.Join(Environment.NewLine, written))) {
                for (var line = reader.ReadLine(); line != null; line = reader.ReadLine()) lines.Add(line);
            }
            CollectionAssert.AreEqual(written, lines, "Each option is one line.");

            var read = ParseLikeTheServer(SplitByTheWindowsRules(string.Join(" ", lines)));

            var expected = ServerArguments.SingleLine(value);
            Assert.AreEqual(game.Id.ToString(), read["id"]);
            Assert.AreEqual(expected, read["name"]);
            Assert.AreEqual("host-id", read["hostuserid"]);
            Assert.AreEqual(expected, read["hostusername"]);
            Assert.AreEqual(expected, read["gamename"]);
            Assert.AreEqual(game.GameId.ToString(), read["gameid"]);
            Assert.AreEqual("1.2.3.4", read["gameversion"]);
            Assert.AreEqual("127.0.0.1:1234", read["bind"]);
            Assert.AreEqual(expected, read["password"]);
            Assert.AreEqual("21234", read["broadcastport"]);
            Assert.AreEqual("http://example.invalid/icon.png?a=" + expected, read["gameiconurl"]);
            Assert.AreEqual("set", read["spectators"]);
            Assert.AreEqual(Published, read["published"], "The published copy must reach the server.");
            Assert.AreEqual(string.Empty, read["left over"]);
            Assert.IsFalse(read.ContainsKey("local"));
        }

        [Test]
        public void SingleLine_TurnsLineBreaksAndControlCharactersIntoSpaces() {
            Assert.AreEqual("a  b c d e", ServerArguments.SingleLine("a\r\nb\tc\u2028d\0e"));
            Assert.AreEqual("unchanged \"value\"", ServerArguments.SingleLine("unchanged \"value\""));
            Assert.AreEqual(string.Empty, ServerArguments.SingleLine(null));
        }

        [Test]
        public void IsSingleLine_IsTrue_OnlyForWhatReachesTheServerUnchanged() {
            foreach (var value in new[] { null, "", "secret", "with \"quotes\" and \\ in it", "caf\u00e9 \u4e2d\u6587" }) {
                Assert.IsTrue(ServerArguments.IsSingleLine(value), value);
                Assert.AreEqual(value ?? string.Empty, ServerArguments.SingleLine(value));
            }

            // A password like these would be another password on the server.
            foreach (var value in new[] { "two\nlines", "two\r\nlines", "a\tb", "a\u2028b", "a\u2029b", "a\0b", "\u2028" }) {
                Assert.IsFalse(ServerArguments.IsSingleLine(value), value);
                Assert.AreNotEqual(value, ServerArguments.SingleLine(value));
            }
        }

        [Test]
        public void AValueThatIsMissing_IsAnEmptyValue() {
            CollectionAssert.AreEqual(new[] { "-password=" }, SplitByTheWindowsRules(ServerArguments.Option("password", null)));
        }

        /// <summary>
        /// The options of the game server, with the names it declares in its Program class,
        /// read by the option parser it uses. Every value that was set, by option name.
        /// </summary>
        private static Dictionary<string, string> ParseLikeTheServer(IEnumerable<string> arguments) {
            var read = new Dictionary<string, string>();
            var options = new OptionSet();
            foreach (var name in new[] { "id", "name", "hostuserid", "hostusername", "gamename", "gameid", "gameversion", "bind", "password", "broadcastport", "gameiconurl", "usericonurl", "published" }) {
                var key = name;
                options.Add(key + "=", key, x => read[key] = x);
            }
            foreach (var name in new[] { "spectators", "local", "debug" }) {
                var key = name;
                options.Add(key, key, x => read[key] = "set");
            }

            read["left over"] = string.Join("|", options.Parse(arguments));

            return read;
        }

        /// <summary>
        /// Splits a command line the way a Windows program gets its arguments: spaces and tabs
        /// separate them outside quotes, 2n backslashes and a quote are n backslashes and the
        /// start or end of a quoted part, 2n+1 backslashes and a quote are n backslashes and a
        /// quote, and other backslashes stand for themselves.
        /// </summary>
        private static List<string> SplitByTheWindowsRules(string commandLine) {
            var arguments = new List<string>();
            var current = new StringBuilder();
            var inQuotes = false;
            var started = false;

            for (var i = 0; i < commandLine.Length; i++) {
                var c = commandLine[i];
                if (c == '\\') {
                    var backslashes = 0;
                    while (i < commandLine.Length && commandLine[i] == '\\') {
                        backslashes++;
                        i++;
                    }

                    if (i < commandLine.Length && commandLine[i] == '"') {
                        current.Append('\\', backslashes / 2);
                        if (backslashes % 2 == 1) current.Append('"');
                        else inQuotes = !inQuotes;
                    } else {
                        current.Append('\\', backslashes);
                        i--;
                    }

                    started = true;
                } else if (c == '"') {
                    if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"') {
                        current.Append('"');
                        i++;
                    } else {
                        inQuotes = !inQuotes;
                    }

                    started = true;
                } else if ((c == ' ' || c == '\t') && !inQuotes) {
                    if (started) arguments.Add(current.ToString());
                    current.Clear();
                    started = false;
                } else {
                    current.Append(c);
                    started = true;
                }
            }

            if (started) arguments.Add(current.ToString());

            return arguments;
        }

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string commandLine, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private static List<string> SplitByWindows(string commandLine) {
            int count;
            var pointer = CommandLineToArgvW("server.exe " + commandLine, out count);
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("Windows could not read the command line.");

            try {
                var arguments = new List<string>();
                for (var i = 1; i < count; i++) {
                    arguments.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)));
                }

                return arguments;
            } finally {
                LocalFree(pointer);
            }
        }
    }
}
