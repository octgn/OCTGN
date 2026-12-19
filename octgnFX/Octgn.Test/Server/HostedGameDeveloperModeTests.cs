using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Formatters.Binary;
using NUnit.Framework;
using Octgn.Communication;
using Octgn.Online.Hosting;

namespace Octgn.Test.Server
{
    /// <summary>
    /// The developer mode mark on a table has to survive every way a table travels to the game
    /// list: the copy the server broadcasts, the binary form of that broadcast, and the JSON
    /// form used for the website and for starting the game engine.
    /// </summary>
    [TestFixture]
    public class HostedGameDeveloperModeTests
    {
        private static HostedGame NewGame()
        {
            return new HostedGame
            {
                Id = Guid.NewGuid(),
                GameId = Guid.NewGuid(),
                GameVersion = "1.0",
                Name = "Friday night",
                GameName = "Some game",
                HostUser = new User("host-id", "Host"),
                HostAddress = "127.0.0.1:1234",
                Status = HostedGameStatus.StartedHosting
            };
        }

        [Test]
        public void NewTable_IsNotADeveloperModeTable()
        {
            Assert.IsFalse(NewGame().IsDeveloperMode);
        }

        [Test]
        public void MarkDeveloperMode_SetsTheFlagAndTagsTheName()
        {
            var game = NewGame();

            game.MarkDeveloperMode();

            Assert.IsTrue(game.IsDeveloperMode);
            Assert.AreEqual("[DEV MODE] Friday night", game.Name);
        }

        [Test]
        public void MarkDeveloperMode_Twice_TagsTheNameOnce()
        {
            var game = NewGame();

            game.MarkDeveloperMode();
            game.MarkDeveloperMode();

            Assert.AreEqual("[DEV MODE] Friday night", game.Name);
        }

        [Test]
        public void TagDeveloperMode_NameAlreadyTagged_IsLeftAlone()
        {
            Assert.AreEqual("[dev mode] mine", HostedGame.TagDeveloperMode("[dev mode] mine"));
        }

        [Test]
        public void TagDeveloperMode_NoName_IsJustTheTag()
        {
            Assert.AreEqual("[DEV MODE] ", HostedGame.TagDeveloperMode(null));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Copy_KeepsTheMark(bool includeSensitiveData)
        {
            var game = NewGame();
            game.MarkDeveloperMode();

            // The server broadcasts a copy, never the object itself.
            var copy = new HostedGame(game, includeSensitiveData);

            Assert.IsTrue(copy.IsDeveloperMode);
            Assert.AreEqual("[DEV MODE] Friday night", copy.Name);
        }

        [Test]
        public void Json_KeepsTheMark()
        {
            var game = NewGame();
            game.MarkDeveloperMode();

            var read = HostedGame.Deserialize(HostedGame.Serialize(game));

            Assert.IsTrue(read.IsDeveloperMode);
            Assert.AreEqual("[DEV MODE] Friday night", read.Name);
        }

        [Test]
        public void Json_FromBeforeTheMarkExisted_ReadsAsNotDeveloperMode()
        {
            var json = "{\"Id\":\"" + Guid.NewGuid() + "\",\"Name\":\"Old table\",\"HostAddress\":\"127.0.0.1:1\"}";
            var serialized = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));

            var read = HostedGame.Deserialize(serialized);

            Assert.IsFalse(read.IsDeveloperMode);
            Assert.AreEqual("Old table", read.Name);
        }

        [Test]
        public void BinaryBroadcast_KeepsTheMark()
        {
            var game = NewGame();
            game.MarkDeveloperMode();

            HostedGame read;
            using (var stream = new MemoryStream())
            {
                // The same formatter the game broadcaster and its listeners use.
                var formatter = new BinaryFormatter();
                formatter.Serialize(stream, new HostedGame(game, false));
                stream.Position = 0;
                read = (HostedGame)formatter.Deserialize(stream);
            }

            Assert.IsTrue(read.IsDeveloperMode);
            Assert.AreEqual("[DEV MODE] Friday night", read.Name);
        }

        [Test]
        public void BinaryBroadcast_FromAnOlderServer_CanStillBeRead()
        {
            // A broadcast from a server that doesn't know the mark has no such field. The binary
            // formatter refuses a stream with a field missing, unless the field is marked optional.
            var field = typeof(HostedGame).GetField("_isDeveloperMode", BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.IsNotNull(field, "The mark must be a field of its own, so that it can be optional");
            Assert.IsTrue(field.IsDefined(typeof(OptionalFieldAttribute), false));
        }
    }
}
