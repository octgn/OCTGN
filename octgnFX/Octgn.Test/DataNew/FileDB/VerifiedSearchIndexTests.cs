using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Octgn.DataNew;
using Octgn.DataNew.FileDB;
using Octgn.Library.Exceptions;
using Octgn.Library.Verification;

namespace Octgn.Test.DataNew.FileDB
{
    /// <summary>
    /// What a query finds when the files of a verified game changed after the game was
    /// verified. The collections have the shape of the Games and Sets collections in
    /// DbContext, and the serializers open files the way GameSerializer does.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class VerifiedSearchIndexTests
    {
        public class Item
        {
            public Guid GameId { get; set; }
            public Guid Id { get; set; }
            public string Text { get; set; }
        }

        public class GameItem
        {
            public Guid Id { get; set; }
            public string Text { get; set; }
        }

        private class ItemSerializer : IFileDbSerializer
        {
            public ICollectionDefinition Def { get; set; }

            public object Deserialize(string fileName) {
                var folder = new FileInfo(fileName).Directory;
                return new Item {
                    Id = Guid.Parse(folder.Name),
                    GameId = Guid.Parse(folder.Parent.Parent.Name),
                    Text = ReadText(fileName)
                };
            }

            public byte[] Serialize(object obj) {
                throw new NotSupportedException();
            }
        }

        private class GameItemSerializer : IFileDbSerializer
        {
            public ICollectionDefinition Def { get; set; }

            public object Deserialize(string fileName) {
                return new GameItem {
                    Id = Guid.Parse(new FileInfo(fileName).Directory.Name),
                    Text = ReadText(fileName)
                };
            }

            public byte[] Serialize(object obj) {
                throw new NotSupportedException();
            }
        }

        private static string ReadText(string fileName) {
            using (var reader = new StreamReader(VerifiedGameFile.OpenRead(fileName))) {
                return reader.ReadToEnd();
            }
        }

        private string _root;
        private Guid _game;
        private Guid _otherGame;
        private Guid _a;
        private Guid _b;
        private FileDbConfiguration _config;
        private FileDb _db;

        [SetUp]
        public void SetUp() {
            GameSnapshot.Install(null);

            _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "verified-search-index-tests", Guid.NewGuid().ToString());
            _game = Guid.NewGuid();
            _otherGame = Guid.NewGuid();
            _a = Guid.NewGuid();
            _b = Guid.NewGuid();
            Write(DefinitionOf(_game), "the game");
            Write(SetOf(_game, _a), "a as verified");
            Write(SetOf(_game, _b), "b as verified");
            Write(DefinitionOf(_otherGame), "another game");
            Write(SetOf(_otherGame, _a), "another game's set");

            _config = new FileDbConfiguration()
                .SetDirectory(_root)
                .DefineCollection<GameItem>("GameDatabase")
                .SetPart(x => x.Property(y => y.Id))
                .SetPart(x => x.File("definition.xml"))
                .SetSerializer(new GameItemSerializer())
                .Conf()
                .DefineCollection<Item>("Sets")
                .OverrideRoot(x => x.Directory("GameDatabase"))
                .SetPart(x => x.Property(y => y.GameId))
                .SetPart(x => x.Directory("Sets"))
                .SetPart(x => x.Property(y => y.Id))
                .SetPart(x => x.File("set.xml"))
                .SetSerializer(new ItemSerializer())
                .Conf()
                .SetCacheProvider<FullCacheProvider>()
                .KeepLoadedData();
            _db = new FileDb(_config);
        }

        [TearDown]
        public void TearDown() {
            GameSnapshot.Install(null);
            try {
                Directory.Delete(_root, true);
            } catch (IOException) {
            }
        }

        private string GameFolder(Guid game) {
            return Path.Combine(_root, "GameDatabase", game.ToString());
        }

        private string DefinitionOf(Guid game) {
            return Path.Combine(GameFolder(game), "definition.xml");
        }

        private string SetOf(Guid game, Guid set) {
            return Path.Combine(GameFolder(game), "Sets", set.ToString(), "set.xml");
        }

        private static void Write(string file, string text) {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        private void Verify() {
            GameSnapshot.Install(GameSnapshot.Capture(GameFolder(_game)));
        }

        private string[] Sets(Guid game) {
            return _db.Query<Item>().By(x => x.GameId, Op.Eq, game).Select(x => x.Text).OrderBy(x => x).ToArray();
        }

        private string[] Games() {
            return _db.Query<GameItem>().Select(x => x.Text).OrderBy(x => x).ToArray();
        }

        [Test]
        public void VerifiedGame_LoadsAsItWasVerified() {
            Verify();

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
            CollectionAssert.AreEqual(new[] { "another game", "the game" }, Games());
        }

        [Test]
        public void ASetFileRemovedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            File.Delete(SetOf(_game, _b));

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void ASetFolderRemovedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            Directory.Delete(Path.GetDirectoryName(SetOf(_game, _b)), true);

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void ASetFileChangedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            File.WriteAllText(SetOf(_game, _b), "b changed");

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void ASetFileThatIsLockedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            using (new FileStream(SetOf(_game, _b), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
            }
        }

        [Test]
        public void OnceTheCardsAreLoaded_TheVerifiedCardDataCanBeLetGo() {
            Verify();
            Sets(_game);

            GameSnapshot.Current.ReleaseCardData();
            Directory.Delete(GameFolder(_game), true);

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
            CollectionAssert.AreEqual(new[] { "another game", "the game" }, Games());
        }

        [Test]
        public void CardDataThatIsReadAgainAfterItWasLetGo_AndWasChangedOrRemoved_StopsTheLoad() {
            Verify();
            GameSnapshot.Current.ReleaseCardData();

            File.WriteAllText(SetOf(_game, _b), "b changed");

            var error = Assert.Throws<UserMessageException>(() => Sets(_game));
            Assert.AreEqual(VerificationText.GameFilesChangedWhileLoading, error.Message);

            File.Delete(SetOf(_game, _b));

            Assert.Throws<UserMessageException>(() => Sets(_game));
        }

        [Test]
        public void CardDataThatIsReadAgainAfterItWasLetGo_AndCannotBeRead_StopsTheLoad() {
            Verify();
            GameSnapshot.Current.ReleaseCardData();

            using (new FileStream(SetOf(_game, _b), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                var error = Assert.Throws<UserMessageException>(() => Sets(_game));
                Assert.AreEqual(VerificationText.GameFilesUnreadableWhileLoading, error.Message);
            }

            // Nothing was kept from the failed load.
            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void WhatWasLoadedBeforeTheGameWasVerified_IsLoadedAgainAsVerified() {
            // Something read the game before it was verified, and the database kept it.
            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
            CollectionAssert.AreEqual(new[] { "another game's set" }, Sets(_otherGame));
            Games();

            File.WriteAllText(SetOf(_game, _b), "b as it is verified");
            File.WriteAllText(DefinitionOf(_game), "the game as it is verified");
            File.WriteAllText(SetOf(_otherGame, _a), "another game's set, changed");
            Verify();

            CollectionAssert.AreEqual(new[] { "a as verified", "b as it is verified" }, Sets(_game));
            CollectionAssert.AreEqual(new[] { "another game", "the game as it is verified" }, Games());
            // Another game's data is not verified here, and stays as it was loaded.
            CollectionAssert.AreEqual(new[] { "another game's set" }, Sets(_otherGame));
        }

        [Test]
        public void AFileThatCannotBeRead_OutsideTheVerifiedGame_FailsAsItAlwaysDid() {
            Verify();

            using (new FileStream(SetOf(_otherGame, _a), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                Assert.Catch<IOException>(() => VerifiedGameFile.OpenRead(SetOf(_otherGame, _a)));
            }
        }

        [Test]
        public void ASetAddedAfterTheGameWasVerified_IsNotPartOfTheGame() {
            Verify();

            Write(SetOf(_game, Guid.NewGuid()), "c added");

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void ADefinitionRemovedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            File.Delete(DefinitionOf(_game));

            CollectionAssert.AreEqual(new[] { "another game", "the game" }, Games());
        }

        [Test]
        public void ADefinitionChangedAfterTheGameWasVerified_LoadsFromTheVerifiedCopy() {
            Verify();

            File.WriteAllText(DefinitionOf(_game), "the game, changed");

            CollectionAssert.AreEqual(new[] { "another game", "the game" }, Games());
        }

        [Test]
        public void OtherGames_FollowTheFilesOnDisk() {
            Verify();

            File.WriteAllText(SetOf(_otherGame, _a), "another game's set, changed");
            Write(SetOf(_otherGame, _b), "another game's new set");

            CollectionAssert.AreEqual(new[] { "another game's new set", "another game's set, changed" }, Sets(_otherGame));
        }

        [Test]
        public void WithoutVerification_TheFilesOnDiskAreUsed() {
            File.Delete(SetOf(_game, _b));
            Write(SetOf(_game, Guid.NewGuid()), "c added");

            CollectionAssert.AreEqual(new[] { "a as verified", "c added" }, Sets(_game));
        }

        [Test]
        public void AFolderListMadeBeforeTheGameWasVerified_IsMadeAgain() {
            // The folders are listed and kept, as when something looked at the sets early.
            CollectionAssert.AreEqual(new[] { "another game's set" }, Sets(_otherGame));

            Write(SetOf(_game, Guid.NewGuid()), "c installed before the game was verified");
            Verify();

            Assert.AreEqual(3, Sets(_game).Length);
        }

        [Test]
        public void AFileThatFailedToLoadBeforeTheGameWasVerified_IsTriedAgain() {
            _config.RememberFailedLoad(SetOf(_game, _b));
            Assert.IsTrue(_config.HasFailedToLoad(SetOf(_game, _b)));

            Verify();

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
        }

        [Test]
        public void AfterTheLoad_TheGameNoLongerDependsOnItsFiles() {
            Verify();
            Sets(_game);
            Games();

            Directory.Delete(GameFolder(_game), true);

            CollectionAssert.AreEqual(new[] { "a as verified", "b as verified" }, Sets(_game));
            CollectionAssert.AreEqual(new[] { "another game", "the game" }, Games());
        }
    }
}
