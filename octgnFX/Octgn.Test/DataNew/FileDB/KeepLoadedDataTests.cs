using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Octgn.DataNew.FileDB;

namespace Octgn.Test.DataNew.FileDB
{
    /// <summary>
    /// What the file database does when a file changes after it was loaded: by default it
    /// follows the files, and with <see cref="FileDbConfiguration.KeepLoadedData"/> it keeps
    /// what it loaded. The collection has the shape of the Sets collection in DbContext.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class KeepLoadedDataTests
    {
        public class Item
        {
            public Guid GameId { get; set; }
            public Guid Id { get; set; }
            public string Text { get; set; }
        }

        private class ItemSerializer : IFileDbSerializer
        {
            public int Reads;

            /// <summary>
            /// Runs once, in the middle of the next read of <see cref="DuringNextReadOf"/>.
            /// </summary>
            public Action DuringNextRead;

            public string DuringNextReadOf;

            public ICollectionDefinition Def { get; set; }

            public object Deserialize(string fileName) {
                Interlocked.Increment(ref Reads);
                var folder = new FileInfo(fileName).Directory;
                var text = File.ReadAllText(fileName);
                if (text.StartsWith("broken")) throw new InvalidDataException("The file can't be loaded.");

                if (string.Equals(fileName, DuringNextReadOf, StringComparison.OrdinalIgnoreCase)) {
                    var duringRead = Interlocked.Exchange(ref DuringNextRead, null);
                    if (duringRead != null) duringRead();
                }

                return new Item {
                    Id = Guid.Parse(folder.Name),
                    GameId = Guid.Parse(folder.Parent.Parent.Name),
                    Text = text
                };
            }

            public byte[] Serialize(object obj) {
                throw new NotSupportedException();
            }
        }

        private string _root;
        private Guid _game;
        private Guid _a;
        private Guid _b;
        private ItemSerializer _serializer;
        private FileDbConfiguration _config;
        private FileDb _db;

        [SetUp]
        public void SetUp() {
            _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "keep-loaded-data-tests", Guid.NewGuid().ToString());
            _game = Guid.NewGuid();
            _a = Guid.NewGuid();
            _b = Guid.NewGuid();
            Write(_a, "a as loaded");
            Write(_b, "b as loaded");

            _serializer = new ItemSerializer();
            _config = new FileDbConfiguration()
                .SetDirectory(_root)
                .DefineCollection<Item>("Sets")
                .OverrideRoot(x => x.Directory("GameDatabase"))
                .SetPart(x => x.Property(y => y.GameId))
                .SetPart(x => x.Directory("Sets"))
                .SetPart(x => x.Property(y => y.Id))
                .SetPart(x => x.File("set.xml"))
                .SetSerializer(_serializer)
                .Conf()
                .SetCacheProvider<FullCacheProvider>();
            _db = new FileDb(_config);
        }

        [TearDown]
        public void TearDown() {
            // Lets go of the file watchers, so that the folder can be deleted.
            _config.KeepLoadedData();
            try {
                Directory.Delete(_root, true);
            } catch (IOException) {
            }
        }

        private string FileOf(Guid id) {
            return Path.Combine(_root, "GameDatabase", _game.ToString(), "Sets", id.ToString(), "set.xml");
        }

        private void Write(Guid id, string text) {
            Directory.CreateDirectory(Path.GetDirectoryName(FileOf(id)));
            File.WriteAllText(FileOf(id), text);
        }

        private Item[] Query() {
            return _db.Query<Item>().By(x => x.GameId, Op.Eq, _game).OrderBy(x => x.Text).ToArray();
        }

        private string[] QueryText() {
            return Query().Select(x => x.Text).ToArray();
        }

        /// <summary>
        /// Waits for something the file watcher does on another thread.
        /// </summary>
        private static bool Eventually(Func<bool> condition) {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10)) {
                if (condition()) return true;
                Thread.Sleep(50);
            }
            return condition();
        }

        /// <summary>
        /// Long enough for a file watcher to have reacted, had there been one.
        /// </summary>
        private static void GiveAWatcherTimeToReact() {
            Thread.Sleep(750);
        }

        [Test]
        public void ByDefault_LoadedFilesAreCached() {
            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());

            Assert.AreEqual(2, _serializer.Reads);
            Assert.IsFalse(_config.KeepsLoadedData);
        }

        [Test]
        public void ByDefault_ADeletedFileIsGoneFromTheNextQuery() {
            Query();

            File.Delete(FileOf(_b));

            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());
        }

        [Test]
        public void ByDefault_AChangedFileIsReadAgain() {
            Query();

            File.WriteAllText(FileOf(_a), "a changed");

            Assert.IsTrue(Eventually(() => QueryText().Contains("a changed")));
        }

        [Test]
        public void ByDefault_AFileAddedLaterIsPickedUp() {
            Query();

            Write(Guid.NewGuid(), "c added");

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded", "c added" }, QueryText());
        }

        [Test]
        public void KeepLoadedData_KeepsADeletedFile() {
            _config.KeepLoadedData();
            Query();

            File.Delete(FileOf(_b));
            GiveAWatcherTimeToReact();

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void KeepLoadedData_KeepsADeletedFolder() {
            _config.KeepLoadedData();
            Query();

            Directory.Delete(Path.Combine(_root, "GameDatabase", _game.ToString()), true);
            GiveAWatcherTimeToReact();

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void KeepLoadedData_DoesNotReadAChangedFileAgain() {
            _config.KeepLoadedData();
            Query();

            File.WriteAllText(FileOf(_a), "a changed");
            GiveAWatcherTimeToReact();

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void KeepLoadedData_DoesNotPickUpAFileAddedLater() {
            _config.KeepLoadedData();
            Query();

            Write(Guid.NewGuid(), "c added");

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
        }

        [Test]
        public void KeepLoadedData_TurnedOnAfterLoading_KeepsWhatWasAlreadyLoaded() {
            Query();

            _config.KeepLoadedData();
            File.WriteAllText(FileOf(_a), "a changed");
            File.Delete(FileOf(_b));
            GiveAWatcherTimeToReact();

            // The folders are listed once more, for the first query after it was turned on.
            // Deleting b before that query is the same as b not being installed.
            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());

            Write(_b, "b put back");
            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void KeepLoadedData_StopsTheCacheWatchingFiles() {
            var cache = new FullCacheProvider();
            Assert.IsTrue(cache.WatchesFiles);

            _config.SetCacheProvider(cache);
            _config.KeepLoadedData();
            Assert.IsFalse(cache.WatchesFiles);

            // A cache provider that is set afterwards does not watch either.
            var later = new FullCacheProvider();
            _config.SetCacheProvider(later);
            Assert.IsFalse(later.WatchesFiles);
        }

        [Test]
        public void KeepLoadedData_AQueryNarrowsOnlyItsOwnCopyOfTheFolderList() {
            _config.KeepLoadedData();

            Assert.AreEqual(0, _db.Query<Item>().By(x => x.GameId, Op.Eq, Guid.NewGuid()).Count());
            Assert.AreEqual(2, Query().Length);
        }

        [Test]
        public void ForgetSearchIndex_ListsTheFoldersAgain_AndKeepsWhatWasLoaded() {
            _config.KeepLoadedData();
            Query();

            File.WriteAllText(FileOf(_a), "a changed");
            Write(Guid.NewGuid(), "c added");
            _config.ForgetSearchIndex();

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded", "c added" }, QueryText());
        }

        [Test]
        public void KeepLoadedData_AFileEventAlreadyOnItsWay_DoesNotDropWhatWasLoaded() {
            var cache = (FullCacheProvider)_config.Cache;
            Query();
            CacheObject cached;
            lock (cache.CacheLocker) {
                cached = cache.Cache[FileOf(_a)];
            }

            // The file watcher reports a change on its own thread. Here that report is held
            // up at the cache's lock until the watching has stopped.
            var report = new Thread(cached.InvalidateIfWatching) { IsBackground = true };
            lock (cache.CacheLocker) {
                report.Start();
                Assert.IsTrue(
                    Eventually(() => (report.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0),
                    "the report did not get as far as the cache");
                _config.KeepLoadedData();
            }
            Assert.IsTrue(report.Join(TimeSpan.FromSeconds(10)));

            Assert.IsTrue(cache.ObjectExistsFromPath(FileOf(_a)));
            File.WriteAllText(FileOf(_a), "a changed");
            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void ByDefault_AFileEventDropsWhatWasLoaded() {
            var cache = (FullCacheProvider)_config.Cache;
            Query();
            CacheObject cached;
            lock (cache.CacheLocker) {
                cached = cache.Cache[FileOf(_a)];
            }

            cached.InvalidateIfWatching();

            Assert.IsFalse(cache.ObjectExistsFromPath(FileOf(_a)));
            Assert.IsTrue(cache.ObjectExistsFromPath(FileOf(_b)));
        }

        [Test]
        public void KeepLoadedData_TwoQueriesLoadingTheSameFile_BothUseWhatWasCachedFirst() {
            _config.KeepLoadedData();

            // While the first query is still reading a, the file changes and a second query
            // reads and caches it.
            Item[] second = null;
            _serializer.DuringNextReadOf = FileOf(_a);
            _serializer.DuringNextRead = () => {
                File.WriteAllText(FileOf(_a), "a changed");
                second = Query();
            };
            var first = Query();
            var later = Query();

            var cachedFirst = second.Single(x => x.Id == _a);
            Assert.AreSame(cachedFirst, first.Single(x => x.Id == _a));
            Assert.AreSame(cachedFirst, later.Single(x => x.Id == _a));
        }

        [Test]
        public void ByDefault_AFileLoadedTwice_IsCachedAsItWasReadLast() {
            Item[] second = null;
            _serializer.DuringNextReadOf = FileOf(_a);
            _serializer.DuringNextRead = () => {
                second = Query();
            };
            var first = Query();
            var later = Query();

            Assert.AreNotSame(second.Single(x => x.Id == _a), first.Single(x => x.Id == _a));
            Assert.AreSame(first.Single(x => x.Id == _a), later.Single(x => x.Id == _a));
        }

        [Test]
        public void AFailedLoad_IsRememberedOnlyWhileLoadedDataIsKept() {
            _config.RememberFailedLoad(FileOf(_a));
            Assert.IsFalse(_config.HasFailedToLoad(FileOf(_a)));

            _config.KeepLoadedData();
            Assert.IsFalse(_config.HasFailedToLoad(FileOf(_a)));
            _config.RememberFailedLoad(FileOf(_a));
            Assert.IsTrue(_config.HasFailedToLoad(FileOf(_a)));
            Assert.IsFalse(_config.HasFailedToLoad(FileOf(_b)));

            _config.ForgetSearchIndex();
            Assert.IsFalse(_config.HasFailedToLoad(FileOf(_a)));
        }

        [Test]
        public void KeepLoadedData_AFileThatFailedToLoad_IsLeftOutOfLaterQueries() {
            _config.KeepLoadedData();
            _config.RememberFailedLoad(FileOf(_b));

            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());
            Assert.AreEqual(1, _serializer.Reads);
        }

        [Test]
        public void KeepLoadedData_AFileThatIsLoaded_StaysEvenIfAnotherQueryFailedOnIt() {
            _config.KeepLoadedData();
            Query();

            // One query loaded b. Another one, reading it at the same time, failed on it.
            _config.RememberFailedLoad(FileOf(_b));

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

#if !DEBUG
        // Only a release build skips a file it can't load. A debug build lets the error through.
        [Test]
        public void KeepLoadedData_AFileRepairedAfterItFailedToLoad_IsNotLoadedLater() {
            _config.KeepLoadedData();
            File.WriteAllText(FileOf(_b), "broken b");

            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());

            File.WriteAllText(FileOf(_b), "b repaired");
            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void ByDefault_AFileRepairedAfterItFailedToLoad_IsLoadedByTheNextQuery() {
            File.WriteAllText(FileOf(_b), "broken b");

            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());

            File.WriteAllText(FileOf(_b), "b repaired");
            CollectionAssert.AreEqual(new[] { "a as loaded", "b repaired" }, QueryText());
        }
#endif

        [Test]
        public void WithFreshSearchIndex_ListsTheFoldersAgainAfterItsOwnQueries() {
            _config.KeepLoadedData();
            Query();

            // What removing a game does: look up what is loaded, drop it, then move the files.
            _config.WithFreshSearchIndex(() => {
                foreach (var item in Query().Where(x => x.Id == _b)) {
                    _config.Cache.InvalidateObject(item);
                }
            });
            Directory.Delete(Path.GetDirectoryName(FileOf(_b)), true);

            CollectionAssert.AreEqual(new[] { "a as loaded" }, QueryText());
            Assert.AreEqual(2, _serializer.Reads);
        }

        [Test]
        public void WithFreshSearchIndex_ListsTheFoldersAgain_AlsoWhenTheWorkFails() {
            _config.KeepLoadedData();
            Query();

            Assert.Throws<InvalidOperationException>(() => _config.WithFreshSearchIndex(() => {
                Query();
                throw new InvalidOperationException();
            }));
            Write(Guid.NewGuid(), "c added");

            CollectionAssert.AreEqual(new[] { "a as loaded", "b as loaded", "c added" }, QueryText());
        }
    }
}
