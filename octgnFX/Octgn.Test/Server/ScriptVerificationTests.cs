using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Octgn.Library.Verification;
using Octgn.Online.Hosting;
using Octgn.Server;

namespace Octgn.Test.Server
{
    /// <summary>
    /// What the server does with the game fingerprint a client sends before it says hello.
    /// Each test runs a real server context, with real sockets between the server and its players.
    /// </summary>
    [TestFixture]
    public class ScriptVerificationTests
    {
        private const byte KickId = 2;
        private const byte HelloId = 3;
        private const byte WelcomeId = 5;
        private const byte NewPlayerId = 8;
        private const byte ChatReqId = 21;
        private const byte ChatId = 22;
        private const byte GameFingerprintId = 111;
        private const byte VerificationModeId = 112;
        private const byte PlayerFingerprintId = 113;

        private static readonly string HashA = new string('a', 64);
        private static readonly string HashB = new string('b', 64);

        [Test]
        public void MessageIds_AreTheOnesTheTestsAssume()
        {
            // The ids are positions in Protocol.xml. If these move, the protocol order was changed.
            CollectionAssert.Contains(BinaryParser.AnonymousCalls, HelloId);
            CollectionAssert.Contains(BinaryParser.AnonymousCalls, GameFingerprintId);
            CollectionAssert.DoesNotContain(BinaryParser.AnonymousCalls, ChatReqId);
        }

        [Test]
        public void Hello_WithoutFingerprint_IsRefused()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();
                seat.Hello();

                Assert.IsFalse(seat.Player.SaidHello);
                Assert.AreEqual(TableVerification.Unknown, table.Context.State.Verification,
                    "A refused client must not decide how the table is verified");

                var frames = seat.ReadFrames();
                Assert.AreEqual(1, frames.Count);
                Assert.AreEqual(KickId, frames[0].Id);
                Assert.AreEqual(Octgn.Library.Localization.L.D.ServerMessage__NoGameFingerprint, frames[0].Reader.ReadString());
            }
        }

        [Test]
        public void Hello_WithUnreadableFingerprint_IsRefused()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();
                seat.Socket.Handler.GameFingerprint("1", "not a hash", false);
                seat.Hello();

                Assert.IsFalse(seat.Player.SaidHello);
                Assert.IsNull(seat.Player.Fingerprint);
            }
        }

        [Test]
        public void Hello_WithAnEmptyFingerprint_IsRefused()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();
                seat.Socket.Handler.GameFingerprint("1", string.Empty, false);
                Assert.IsNotNull(seat.Player.Fingerprint, "An empty hash is a readable fingerprint");
                seat.Hello();

                Assert.IsFalse(seat.Player.SaidHello);
                Assert.AreEqual(TableVerification.Unknown, table.Context.State.Verification,
                    "A client with nothing to compare must not become the host everybody is compared with");

                var frames = seat.ReadFrames();
                Assert.AreEqual(1, frames.Count);
                Assert.AreEqual(KickId, frames[0].Id);
                Assert.AreEqual(Octgn.Library.Localization.L.D.ServerMessage__NoGameFingerprint, frames[0].Reader.ReadString());
            }
        }

        [Test]
        public void Hello_WithAnEmptyFingerprint_InDeveloperMode_IsSeated()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();
                seat.Socket.Handler.GameFingerprint("1", string.Empty, true);
                seat.Hello();

                Assert.IsTrue(seat.Player.SaidHello, "Nothing is compared at a developer table");
                Assert.AreEqual(TableVerification.Developer, table.Context.State.Verification);
            }
        }

        [Test]
        public void HostComparison_JoinerWithAnEmptyFingerprint_IsRefused()
        {
            using (var table = new Table())
            {
                table.Join(HashA);

                var seat = table.Connect();
                seat.Socket.Handler.GameFingerprint("1", string.Empty, false);
                seat.Hello();

                Assert.IsFalse(seat.Player.SaidHello);
            }
        }

        [Test]
        public void RefusedForFingerprint_IsNotPutOnTheKickList()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();
                seat.Hello();
                Assert.IsFalse(seat.Player.SaidHello);

                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers,
                    "A player who was refused at the door can come back after fixing their install");
            }
        }

        [Test]
        public void FirstPlayer_NormalClient_MakesAHostComparisonTable()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA);

                Assert.IsTrue(host.Player.SaidHello);
                Assert.AreEqual(Player.HOSTPLAYERID, host.Player.Id);
                Assert.AreEqual(TableVerification.Host, table.Context.State.Verification);
                Assert.IsFalse(table.Context.Game.IsDeveloperMode);
                Assert.AreEqual("Verification fixture", table.Context.Game.Name);
                Assert.AreEqual("1:" + HashA, table.Context.State.TableFingerprint);

                var frames = host.ReadFrames();
                var mode = frames.Single(x => x.Id == VerificationModeId);
                Assert.AreEqual((byte)TableVerification.Host, mode.Reader.ReadByte());
                Assert.AreEqual("1:" + HashA, mode.Reader.ReadString());

                Assert.Less(IndexOf(frames, WelcomeId), IndexOf(frames, VerificationModeId),
                    "The client must know who it is before it is told about the table");

                var own = frames.Single(x => x.Id == PlayerFingerprintId);
                Assert.Less(IndexOf(frames, NewPlayerId), IndexOf(frames, PlayerFingerprintId),
                    "A fingerprint is only useful once the client knows the player it belongs to");
                Assert.AreEqual(host.Player.Id, own.Reader.ReadByte());
                Assert.AreEqual("1:" + HashA, own.Reader.ReadString());
                Assert.IsFalse(own.Reader.ReadBoolean());
            }
        }

        [Test]
        public void HostComparison_PlayerWithDifferentFiles_IsLetInAndEveryoneIsTold()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA);
                host.ReadFrames();

                var joiner = table.Join(HashB);

                Assert.IsTrue(joiner.Player.SaidHello, "Nobody is turned away when the comparison is with the host's copy");
                Assert.AreEqual(TableVerification.Host, table.Context.State.Verification);
                Assert.AreEqual("1:" + HashA, table.Context.State.TableFingerprint, "The table keeps the host's fingerprint");

                // The host hears about the newcomer's files.
                var toHost = host.ReadFrames().Single(x => x.Id == PlayerFingerprintId);
                Assert.AreEqual(joiner.Player.Id, toHost.Reader.ReadByte());
                Assert.AreEqual("1:" + HashB, toHost.Reader.ReadString());
                Assert.IsFalse(toHost.Reader.ReadBoolean());

                // The newcomer hears how the table is verified, and about everybody's files, their own included.
                var toJoiner = joiner.ReadFrames();
                var mode = toJoiner.Single(x => x.Id == VerificationModeId);
                Assert.AreEqual((byte)TableVerification.Host, mode.Reader.ReadByte());
                Assert.AreEqual("1:" + HashA, mode.Reader.ReadString());

                var fingerprints = toJoiner.Where(x => x.Id == PlayerFingerprintId)
                    .ToDictionary(x => x.Reader.ReadByte(), x => x.Reader.ReadString());
                Assert.AreEqual(2, fingerprints.Count);
                Assert.AreEqual("1:" + HashB, fingerprints[joiner.Player.Id]);
                Assert.AreEqual("1:" + HashA, fingerprints[host.Player.Id]);
            }
        }

        [Test]
        public void HostComparison_DeveloperModeJoiner_IsRefused()
        {
            using (var table = new Table())
            {
                table.Join(HashA);

                var joiner = table.Connect();
                joiner.Socket.Handler.GameFingerprint("1", HashA, true);
                joiner.Hello();

                Assert.IsFalse(joiner.Player.SaidHello);
                var kick = joiner.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(Octgn.Library.Localization.L.D.ServerMessage__DeveloperModeNotAllowed, kick.Reader.ReadString());
                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers);
            }
        }

        [Test]
        public void FirstPlayer_DeveloperMode_MakesADeveloperTable()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA, devMode: true);

                Assert.IsTrue(host.Player.SaidHello);
                Assert.AreEqual(TableVerification.Developer, table.Context.State.Verification);
                Assert.IsTrue(table.Context.Game.IsDeveloperMode, "The game list is fed from this object");
                Assert.AreEqual("[DEV MODE] Verification fixture", table.Context.Game.Name);

                var frames = host.ReadFrames();
                Assert.AreEqual((byte)TableVerification.Developer, frames.Single(x => x.Id == VerificationModeId).Reader.ReadByte());

                var own = frames.Single(x => x.Id == PlayerFingerprintId);
                own.Reader.ReadByte();
                own.Reader.ReadString();
                Assert.IsTrue(own.Reader.ReadBoolean(), "Everybody is told which players run in developer mode");
            }
        }

        [Test]
        public void DeveloperTable_TakesNormalAndDeveloperModeJoiners()
        {
            using (var table = new Table())
            {
                table.Join(HashA, devMode: true);

                var normal = table.Join(HashB);
                var developer = table.Join(HashB, devMode: true);

                Assert.IsTrue(normal.Player.SaidHello);
                Assert.IsTrue(developer.Player.SaidHello);
                Assert.AreEqual(TableVerification.Developer, table.Context.State.Verification);
                Assert.AreEqual((byte)TableVerification.Developer,
                    normal.ReadFrames().Single(x => x.Id == VerificationModeId).Reader.ReadByte(),
                    "A normal client is told that it sat down at a developer table");
            }
        }

        private static PublishedGame Published(string hash)
        {
            PublishedGame published;
            Assert.IsTrue(PublishedGame.TryParseArgument("1:" + hash, out published));
            return published;
        }

        private static string NotThePublishedFiles
        {
            get { return string.Format(Octgn.Library.Localization.L.D.ServerMessage__NotThePublishedFiles_Format, "Verification fixture game", new Version("1.0")); }
        }

        [Test]
        public void PublishedGame_HostWithThePublishedFiles_MakesAPublishedCheckTable()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Join(HashA);

                Assert.IsTrue(host.Player.SaidHello);
                Assert.AreEqual(TableVerification.Published, table.Context.State.Verification);
                Assert.AreEqual("1:" + HashA, table.Context.State.TableFingerprint);
                Assert.IsFalse(table.Context.Game.IsDeveloperMode);

                var mode = host.ReadFrames().Single(x => x.Id == VerificationModeId);
                Assert.AreEqual((byte)TableVerification.Published, mode.Reader.ReadByte());
                Assert.AreEqual("1:" + HashA, mode.Reader.ReadString());
            }
        }

        [Test]
        public void PublishedGame_HostWithOtherFiles_IsRefused()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Connect();
                host.Socket.Handler.GameFingerprint("1", HashB, false);
                host.Hello();

                Assert.IsFalse(host.Player.SaidHello, "The host is checked like everybody else");
                Assert.AreEqual(TableVerification.Unknown, table.Context.State.Verification);

                var kick = host.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(NotThePublishedFiles, kick.Reader.ReadString());
                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers, "They can come back with the right files");
            }
        }

        [Test]
        public void PublishedGame_JoinerWithOtherFiles_IsRefused_AndNobodyElseHearsOfIt()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Join(HashA);
                host.ReadFrames();

                var joiner = table.Connect();
                joiner.Socket.Handler.GameFingerprint("1", HashB, false);
                joiner.Hello();

                Assert.IsFalse(joiner.Player.SaidHello);
                var kick = joiner.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(NotThePublishedFiles, kick.Reader.ReadString());

                CollectionAssert.IsEmpty(host.ReadFrames());
                Assert.AreEqual(1, table.Context.State.Players.Players.Count());
                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers);
            }
        }

        [Test]
        public void PublishedGame_JoinerWithThePublishedFiles_IsLetIn()
        {
            using (var table = new Table(Published(HashA)))
            {
                table.Join(HashA);

                var joiner = table.Join(HashA);

                Assert.IsTrue(joiner.Player.SaidHello);
                Assert.AreEqual((byte)TableVerification.Published,
                    joiner.ReadFrames().Single(x => x.Id == VerificationModeId).Reader.ReadByte());
            }
        }

        [Test]
        public void PublishedGame_ClientThatCouldNotHashItsFiles_IsRefused()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Connect();
                host.Socket.Handler.GameFingerprint("1", string.Empty, false);
                host.Hello();

                Assert.IsFalse(host.Player.SaidHello);
                Assert.AreEqual(KickId, host.ReadFrames().Single().Id);
            }
        }

        [Test]
        public void PublishedGame_SameHashInAnotherFormat_IsRefused()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Connect();
                host.Socket.Handler.GameFingerprint("2", HashA, false);
                host.Hello();

                Assert.IsFalse(host.Player.SaidHello, "A hash only means something together with the rules it was made by");
            }
        }

        [Test]
        public void PublishedGame_HostInDeveloperMode_MakesADeveloperTable_WhereNothingIsCompared()
        {
            using (var table = new Table(Published(HashA)))
            {
                var host = table.Join(HashB, devMode: true);

                Assert.IsTrue(host.Player.SaidHello);
                Assert.AreEqual(TableVerification.Developer, table.Context.State.Verification);
                Assert.AreEqual("1:" + HashB, table.Context.State.TableFingerprint);
                Assert.IsTrue(table.Context.Game.IsDeveloperMode, "It must show in the game list");

                var joiner = table.Join(HashB);
                Assert.IsTrue(joiner.Player.SaidHello);
            }
        }

        [Test]
        public void PublishedGame_Reconnect_WithOtherFiles_IsRefused()
        {
            using (var table = new Table(Published(HashA)))
            {
                table.Join(HashA);
                var other = table.Join(HashA);

                var back = table.Connect();
                back.Socket.Handler.GameFingerprint("1", HashB, false);
                back.HelloAgain(other);

                Assert.AreEqual("1:" + HashA, other.Player.Fingerprint.Value, "The seat keeps what it had");
                var kick = back.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(NotThePublishedFiles, kick.Reader.ReadString());
            }
        }

        private static PublishedVersions OtherVersions(string version, string hash)
        {
            return new PublishedVersions(new[] { new KeyValuePair<Version, PublishedGame>(new Version(version), Published(hash)) });
        }

        [Test]
        public void PublishedGame_PlayerWithAnotherVersion_AndThePublishedFilesOfThatVersion_IsLetIn()
        {
            // The table plays 1.0. The hosting service also knows what the published 1.1 looks like.
            using (var table = new Table(Published(HashA), OtherVersions("1.1", HashB)))
            {
                var host = table.Join(HashA);
                host.ReadFrames();

                var newer = table.Join(HashB, gameVersion: new Version(1, 1, 0, 0));

                Assert.IsTrue(newer.Player.SaidHello, "Players with different versions of a game could always share a table, and still can");
                Assert.AreEqual(2, table.Context.State.Players.Players.Count());
                Assert.AreEqual(TableVerification.Published, table.Context.State.Verification);
                Assert.AreEqual("1:" + HashA, table.Context.State.TableFingerprint, "The table is still the 1.0 table it was");
            }
        }

        [Test]
        public void PublishedGame_PlayerWithAnotherVersion_AndFilesThatAreNotThatVersions_IsRefused()
        {
            using (var table = new Table(Published(HashA), OtherVersions("1.1", HashB)))
            {
                table.Join(HashA);

                // Says it has 1.1, and has the files of the table's version: not the published 1.1.
                var joiner = table.Connect();
                joiner.Socket.Handler.GameFingerprint("1", HashA, false);
                joiner.Hello(new Version(1, 1));

                Assert.IsFalse(joiner.Player.SaidHello);
                var kick = joiner.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(
                    string.Format(Octgn.Library.Localization.L.D.ServerMessage__NotThePublishedFiles_Format, "Verification fixture game", new Version(1, 1)),
                    kick.Reader.ReadString());
                Assert.AreEqual(1, table.Context.State.Players.Players.Count());
            }
        }

        [Test]
        public void PublishedGame_PlayerWithAVersionTheTableKnowsNoPublishedCopyOf_IsRefused_AndToldWhatToDo()
        {
            using (var table = new Table(Published(HashA), OtherVersions("1.1", HashB)))
            {
                table.Join(HashA);

                var joiner = table.Connect();
                joiner.Socket.Handler.GameFingerprint("1", HashB, false);
                joiner.Hello(new Version(1, 2));

                Assert.IsFalse(joiner.Player.SaidHello);
                var kick = joiner.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                var text = kick.Reader.ReadString();
                Assert.AreEqual(
                    string.Format(Octgn.Library.Localization.L.D.ServerMessage__NoPublishedCopyOfYourVersion_Format, "Verification fixture game", new Version(1, 2), new Version("1.0")),
                    text);
                StringAssert.Contains("1.2", text);
                StringAssert.Contains("Update the game", text);
                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers, "They can come back after updating");
            }
        }

        [Test]
        public void PublishedGame_PlayerWithAnotherVersion_WhenNoOtherVersionIsKnown_IsRefused()
        {
            using (var table = new Table(Published(HashA)))
            {
                table.Join(HashA);

                var joiner = table.Connect();
                joiner.Socket.Handler.GameFingerprint("1", HashA, false);
                joiner.Hello(new Version(1, 1));

                Assert.IsFalse(joiner.Player.SaidHello, "The same files under another version number are not a check that was passed");
                Assert.AreEqual(KickId, joiner.ReadFrames().Single().Id);
            }
        }

        [Test]
        public void HostComparison_PlayerWithAnotherVersion_IsLetInAndCompared_AsBefore()
        {
            using (var table = new Table())
            {
                table.Join(HashA);
                var newer = table.Join(HashB, gameVersion: new Version(1, 1));

                Assert.IsTrue(newer.Player.SaidHello);
                Assert.AreEqual(TableVerification.Host, table.Context.State.Verification);
            }
        }

        [Test]
        public void UnpublishedVersionOfAPublishedGame_NormalHost_IsRefused()
        {
            using (var table = new Table(PublishedGame.UnknownVersion))
            {
                var host = table.Connect();
                host.Socket.Handler.GameFingerprint("1", HashA, false);
                host.Hello();

                Assert.IsFalse(host.Player.SaidHello);
                Assert.AreEqual(TableVerification.Unknown, table.Context.State.Verification);

                var kick = host.ReadFrames().Single();
                Assert.AreEqual(KickId, kick.Id);
                Assert.AreEqual(
                    string.Format(Octgn.Library.Localization.L.D.ServerMessage__NotAPublishedVersion_Format, "Verification fixture game", new Version("1.0")),
                    kick.Reader.ReadString());
                CollectionAssert.IsEmpty(table.Context.State.Players.KickedPlayers);
            }
        }

        [Test]
        public void UnpublishedVersionOfAPublishedGame_DeveloperModeHost_MakesADeveloperTable()
        {
            using (var table = new Table(PublishedGame.UnknownVersion))
            {
                var host = table.Join(HashA, devMode: true);

                Assert.IsTrue(host.Player.SaidHello, "This is how a game developer tests a version before publishing it");
                Assert.AreEqual(TableVerification.Developer, table.Context.State.Verification);
                Assert.IsTrue(table.Context.Game.IsDeveloperMode);

                var joiner = table.Join(HashB);
                Assert.IsTrue(joiner.Player.SaidHello);
            }
        }

        [Test]
        public void NothingKnownAboutThePublishedGame_IsAHostComparisonTable()
        {
            using (var table = new Table(PublishedGame.None))
            {
                table.Join(HashA);
                var joiner = table.Join(HashB);

                Assert.IsTrue(joiner.Player.SaidHello);
                Assert.AreEqual(TableVerification.Host, table.Context.State.Verification);
            }
        }

        [Test]
        public void Fingerprint_CannotBeChangedAfterHello()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA);

                host.Socket.Handler.GameFingerprint("1", HashB, true);

                Assert.AreEqual("1:" + HashA, host.Player.Fingerprint.Value);
                Assert.IsFalse(host.Player.Fingerprint.DevMode);
            }
        }

        [Test]
        public void Reconnect_SendsTheNewFingerprintToEveryone_AndKeepsTheTableFingerprint()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA);
                var other = table.Join(HashA);
                host.ReadFrames();
                other.ReadFrames();

                // The second player drops and comes back with different files.
                var back = table.Connect();
                back.Socket.Handler.GameFingerprint("1", HashB, false);
                back.HelloAgain(other);

                Assert.AreEqual("1:" + HashB, other.Player.Fingerprint.Value);
                Assert.AreEqual("1:" + HashA, table.Context.State.TableFingerprint);

                var toHost = host.ReadFrames().Single(x => x.Id == PlayerFingerprintId);
                Assert.AreEqual(other.Player.Id, toHost.Reader.ReadByte());
                Assert.AreEqual("1:" + HashB, toHost.Reader.ReadString());

                var toReturning = back.ReadFrames();
                Assert.AreEqual(1, toReturning.Count(x => x.Id == VerificationModeId));
                Assert.AreEqual(2, toReturning.Count(x => x.Id == PlayerFingerprintId));
            }
        }

        [Test]
        public void Reconnect_InDeveloperMode_ToANormalTable_IsRefused()
        {
            using (var table = new Table())
            {
                table.Join(HashA);
                var other = table.Join(HashA);

                var back = table.Connect();
                back.Socket.Handler.GameFingerprint("1", HashA, true);
                back.HelloAgain(other);

                Assert.IsFalse(other.Player.Fingerprint.DevMode, "The seat keeps what it had");
                Assert.AreEqual(KickId, back.ReadFrames().Single().Id);
            }
        }

        [Test]
        public void OverTheWire_FingerprintThenHello_SeatsThePlayer()
        {
            using (var table = new Table())
            {
                var seat = table.Connect();

                seat.Send(GameFingerprintId, w => { w.Write("1"); w.Write(HashA); w.Write(false); });
                seat.Send(HelloId, w => WriteHello(w, table, "Wire player", 77));

                Assert.IsTrue(WaitFor(() => seat.Player.SaidHello), "The fingerprint must get through before Hello does");
                Assert.AreEqual("1:" + HashA, seat.Player.Fingerprint.Value);
                Assert.AreEqual(TableVerification.Host, table.Context.State.Verification);
            }
        }

        [Test]
        public void OverTheWire_MessagesBeforeHello_AreDropped()
        {
            using (var table = new Table())
            {
                var host = table.Join(HashA);
                host.ReadFrames();

                // Somebody connects and talks without ever saying hello.
                var stranger = table.Connect();
                stranger.Send(ChatReqId, w => w.Write("let me in"));

                // Then they join properly. Everything they sent is handled in order, so once the
                // host hears of the new player, the chat line has been dealt with as well.
                stranger.Send(GameFingerprintId, w => { w.Write("1"); w.Write(HashA); w.Write(false); });
                stranger.Send(HelloId, w => WriteHello(w, table, "Stranger", 78));
                Assert.IsTrue(WaitFor(() => stranger.Player.SaidHello));

                var toHost = host.ReadFrames();
                Assert.IsTrue(toHost.Any(x => x.Id == NewPlayerId));
                Assert.IsFalse(toHost.Any(x => x.Id == ChatId), "A connection that hasn't said hello can't chat to the table");
            }
        }

        private static void WriteHello(BinaryWriter writer, Table table, string nick, ulong pkey)
        {
            writer.Write(nick);
            writer.Write(Guid.NewGuid().ToString());
            writer.Write(pkey);
            writer.Write("Verification fixture");
            writer.Write(table.Context.Config.ServerVersion.ToString());
            writer.Write(table.Context.Config.ServerVersion.ToString());
            writer.Write(table.Context.Game.GameId.ToByteArray());
            writer.Write(table.Context.Game.GameVersion);
            writer.Write(string.Empty);
            writer.Write(false);
        }

        private static int IndexOf(List<Received> frames, byte id)
        {
            return frames.FindIndex(x => x.Id == id);
        }

        private static bool WaitFor(Func<bool> condition)
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (condition()) return true;
                Thread.Sleep(10);
            }
            return condition();
        }

        /// <summary>
        /// One message as it arrives at a client: the id, and a reader placed on the first argument.
        /// </summary>
        private sealed class Received
        {
            public byte Id;
            public BinaryReader Reader;
        }

        /// <summary>
        /// One connection to the table: the server's side of it, and the client's end of the socket.
        /// </summary>
        private sealed class Seat
        {
            private readonly Table _table;
            private readonly TcpClient _peer;
            private readonly ulong _pkey;

            public ServerSocket Socket { get; }
            public Player Player { get; }

            public Seat(Table table, ServerSocket socket, Player player, TcpClient peer, ulong pkey)
            {
                _table = table;
                Socket = socket;
                Player = player;
                _peer = peer;
                _pkey = pkey;
            }

            /// <param name="gameVersion">The version of the game the client has, or null for the one the table plays.</param>
            public void Hello(Version gameVersion = null)
            {
                var context = _table.Context;
                Socket.Handler.Hello("Player " + _pkey, Guid.NewGuid().ToString(), _pkey, "Verification fixture",
                    context.Config.ServerVersion, context.Config.ServerVersion, context.Game.GameId,
                    gameVersion ?? new Version(context.Game.GameVersion), string.Empty, false);
            }

            public void HelloAgain(Seat old)
            {
                var context = _table.Context;
                Socket.Handler.HelloAgain(old.Player.Id, old.Player.Nick, old.Player.UserId, old.Player.Pkey, "Verification fixture",
                    context.Config.ServerVersion, context.Config.ServerVersion, context.Game.GameId,
                    new Version(context.Game.GameVersion), string.Empty);
            }

            /// <summary>
            /// Sends one message the way a client does: length, muted counter, message id, arguments.
            /// </summary>
            public void Send(byte id, Action<BinaryWriter> arguments)
            {
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(0);
                    writer.Write(0);
                    writer.Write(id);
                    arguments(writer);
                    writer.Flush();
                    writer.Seek(0, SeekOrigin.Begin);
                    writer.Write((int)stream.Length);
                    writer.Flush();
                    _peer.Client.Send(stream.ToArray());
                }
            }

            /// <summary>
            /// Everything the server has sent to this client since the last call.
            /// </summary>
            public List<Received> ReadFrames()
            {
                var frames = new List<Received>();
                var socket = _peer.Client;
                var header = new byte[4];

                // The server writes on the calling thread, so what it sent is already on its way.
                // Loopback delivery still takes a moment.
                while (socket.Poll(200 * 1000, SelectMode.SelectRead) && socket.Available > 0)
                {
                    ReadExactly(socket, header, 4);
                    var length = BitConverter.ToInt32(header, 0);
                    var body = new byte[length - 4];
                    ReadExactly(socket, body, body.Length);

                    var reader = new BinaryReader(new MemoryStream(body));
                    reader.ReadInt32(); // the muted counter
                    frames.Add(new Received { Id = reader.ReadByte(), Reader = reader });
                }

                return frames;
            }

            private static void ReadExactly(Socket socket, byte[] buffer, int count)
            {
                var read = 0;
                while (read < count)
                {
                    var got = socket.Receive(buffer, read, count - read, SocketFlags.None);
                    if (got == 0) throw new EndOfStreamException("The server closed the connection in the middle of a message.");
                    read += got;
                }
            }
        }

        private sealed class Table : IDisposable
        {
            private readonly Octgn.Server.Server _server;
            private readonly List<TcpClient> _clients = new List<TcpClient>();
            private readonly List<ServerSocket> _sockets = new List<ServerSocket>();
            private ulong _nextKey = 1;

            public GameContext Context { get { return _server.Context; } }

            /// <param name="published">What a hosting service would have told the server, or null for a table nobody vouches for.</param>
            /// <param name="otherVersions">The published copies of other versions of the game the hosting service would have passed.</param>
            public Table(PublishedGame published = null, PublishedVersions otherVersions = null)
            {
                var config = new Config { IsLocal = true, PlayerTimeoutSeconds = 3600 };
                if (published != null) config.Published = published;
                if (otherVersions != null) config.PublishedVersions = otherVersions;
                var hostedGame = new HostedGame
                {
                    Id = Guid.NewGuid(),
                    GameId = Guid.NewGuid(),
                    GameVersion = "1.0",
                    Name = "Verification fixture",
                    GameName = "Verification fixture game",
                    HostAddress = "127.0.0.1:1",
                    Status = HostedGameStatus.StartedHosting
                };
                // Construct only: Server.Start would also start UDP broadcasting.
                _server = new Octgn.Server.Server(config, hostedGame, 21236);
                try
                {
                    StopTimer("_pingTimer");
                    StopTimer("_disconnectedPlayerTimer");
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            /// <summary>
            /// A client that has connected and has said nothing yet.
            /// </summary>
            public Seat Connect()
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                TcpClient accepted;
                TcpClient peer;
                try
                {
                    listener.Start();
                    peer = new TcpClient(AddressFamily.InterNetwork);
                    _clients.Add(peer);
                    peer.Connect((IPEndPoint)listener.LocalEndpoint);
                    accepted = listener.AcceptTcpClient();
                    _clients.Add(accepted);
                }
                finally
                {
                    listener.Stop();
                    listener.Server.Dispose();
                }

                var socket = new ServerSocket(accepted, _server);
                _sockets.Add(socket);
                Context.State.Players.AddClient(socket);
                var player = Context.State.Players.Clients.Last();

                return new Seat(this, socket, player, peer, _nextKey++);
            }

            /// <summary>
            /// A client that sends its fingerprint and says hello.
            /// </summary>
            public Seat Join(string hash, bool devMode = false, Version gameVersion = null)
            {
                var seat = Connect();
                seat.Socket.Handler.GameFingerprint(GameManifest.CurrentFormat, hash, devMode);
                seat.Hello(gameVersion);

                return seat;
            }

            private void StopTimer(string fieldName)
            {
                var timer = (Timer)typeof(PlayerCollection)
                    .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Context.State.Players);
                using (var drained = new ManualResetEvent(false))
                {
                    timer.Dispose(drained);
                    Assert.IsTrue(drained.WaitOne(TimeSpan.FromSeconds(5)),
                        "Collection timer callbacks must finish before the test drives the table");
                }
            }

            public void Dispose()
            {
                try
                {
                    foreach (var socket in _sockets)
                        socket.Disconnect();
                    foreach (var client in _clients)
                        client.Close();
                }
                finally
                {
                    try
                    {
                        Context.State.Players.Dispose();
                    }
                    finally
                    {
                        _server.Dispose();
                        // Server.Dispose does not dispose its unstarted broadcaster timer or its listener.
                        ((IDisposable)typeof(Octgn.Server.Server).GetField("_broadcaster",
                            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_server)).Dispose();
                        ((TcpListener)typeof(Octgn.Server.Server).GetField("_tcp",
                            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_server)).Server.Dispose();
                    }
                }
            }
        }
    }
}
