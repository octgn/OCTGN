using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class PublishedGameCatalogTests
    {
        private static readonly Guid GameId = Guid.Parse("844d5fe3-bdb5-4ad2-ba83-88c2c2db6d88");
        private static readonly Version V1 = new Version(1, 0, 0, 0);
        private static readonly Version V2 = new Version(2, 0, 0, 0);

        /// <summary>
        /// A feed kept in memory, which counts how often it is asked.
        /// </summary>
        private sealed class Feed : IPublishedGameSource
        {
            private readonly Dictionary<Guid, Dictionary<Version, string>> _games = new Dictionary<Guid, Dictionary<Version, string>>();

            public string Name { get; set; } = "test feed";
            public int Asked;
            public Exception Fails;
            public bool NoDefinition;
            public ManualResetEventSlim Gate;
            public Version LastVersion;

            public Feed Publish(Guid gameId, Version version, string script)
            {
                if (!_games.ContainsKey(gameId)) _games[gameId] = new Dictionary<Version, string>();
                _games[gameId][version] = script;
                return this;
            }

            public bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files)
            {
                Interlocked.Increment(ref Asked);
                LastVersion = version;
                files = null;

                if (Gate != null) Gate.Wait();
                if (Fails != null) throw Fails;

                Dictionary<Version, string> versions;
                if (!_games.TryGetValue(gameId, out versions)) return false;

                string script;
                if (versions.TryGetValue(version, out script)) files = Package(script, NoDefinition);

                return true;
            }

            public int Listed;
            public Exception ListFails;

            public IEnumerable<Version> Versions(Guid gameId)
            {
                Interlocked.Increment(ref Listed);

                if (ListFails != null) throw ListFails;

                Dictionary<Version, string> versions;
                return _games.TryGetValue(gameId, out versions) ? versions.Keys.ToArray() : new Version[0];
            }
        }

        private static KeyValuePair<string, Func<Stream>>[] Package(string script, bool noDefinition = false)
        {
            var files = new List<KeyValuePair<string, Func<Stream>>>();
            if (!noDefinition) files.Add(File("def\\definition.xml", "the game"));
            files.Add(File("def\\scripts\\actions.py", script));
            return files.ToArray();
        }

        private static KeyValuePair<string, Func<Stream>> File(string path, string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            return new KeyValuePair<string, Func<Stream>>(path, () => new MemoryStream(bytes));
        }

        private static string FingerprintOf(string script)
        {
            return GameManifest.CurrentFormat + ":" + PublishedGame.HashPackage(Package(script)).Hash;
        }

        private sealed class Clock
        {
            public DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            public DateTime Read() { return Now; }
        }

        [Test]
        public void PublishedVersion_IsKnown_WithTheHashOfThePackage()
        {
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });

            var published = catalog.Lookup(GameId, V1);

            Assert.AreEqual(PublishedGameStatus.Known, published.Status);
            Assert.AreEqual(FingerprintOf("one"), published.Fingerprint);
        }

        [Test]
        public void EachVersion_HasItsOwnHash()
        {
            var feed = new Feed().Publish(GameId, V1, "one").Publish(GameId, V2, "two");
            var catalog = new PublishedGameCatalog(new[] { feed });

            Assert.AreEqual(FingerprintOf("one"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(FingerprintOf("two"), catalog.Lookup(GameId, V2).Fingerprint);
        }

        [Test]
        public void ShortAndLongFormOfAVersion_AreTheSameVersion()
        {
            var feed = new Feed().Publish(GameId, new Version(1, 2, 0, 0), "one");
            var catalog = new PublishedGameCatalog(new[] { feed });

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, new Version(1, 2)).Status);
            Assert.AreEqual(new Version(1, 2, 0, 0), feed.LastVersion);
            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, new Version(1, 2, 0)).Status);
            Assert.AreEqual(1, feed.Asked, "The second question is answered from memory");
        }

        [Test]
        public void KnownHash_IsKeptForGood_AndTheFeedIsNotAskedAgain()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            catalog.Lookup(GameId, V1);

            // Years later, and even when the package was replaced without changing its version.
            clock.Now += TimeSpan.FromDays(3650);
            feed.Publish(GameId, V1, "one, changed");

            Assert.AreEqual(FingerprintOf("one"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(1, feed.Asked);
        }

        [Test]
        public void TheIndexOnDisk_AnswersWithoutTheFeed_AfterARestart()
        {
            var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "published-index-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var feed = new Feed().Publish(GameId, V1, "one");
                new PublishedGameCatalog(new[] { feed }, null, new PublishedGameIndex(file)).Lookup(GameId, V1);

                // The service starts again, and the feed is down.
                var down = new Feed { Fails = new IOException("feed is down") };
                var restarted = new PublishedGameCatalog(new[] { down }, null, new PublishedGameIndex(file));

                Assert.AreEqual(FingerprintOf("one"), restarted.Lookup(GameId, V1).Fingerprint);
                Assert.AreEqual(0, down.Asked);
            }
            finally
            {
                System.IO.File.Delete(file);
            }
        }

        [Test]
        public void GameThatIsNotOnAnyFeed_IsNone_AndThatIsRemembered()
        {
            var clock = new Clock();
            var feed = new Feed();
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(1, feed.Asked);

            clock.Now += catalog.NotPublishedLifetime + TimeSpan.FromSeconds(1);
            feed.Publish(GameId, V1, "one");

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
        }

        [Test]
        public void VersionThatIsNotPublished_OfAGameThatIs_IsUnknownVersion()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(1, feed.Asked);

            // It is published a moment later, and players host it right away.
            feed.Publish(GameId, V2, "two");
            clock.Now += catalog.UnknownVersionLifetime + TimeSpan.FromSeconds(1);

            Assert.AreEqual(FingerprintOf("two"), catalog.Lookup(GameId, V2).Fingerprint);
        }

        [Test]
        public void FeedThatCannotBeRead_IsUnavailable_AndIsAskedAgainNextTime()
        {
            var feed = new Feed { Fails = new IOException("feed is down") }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });
            var problems = new List<string>();
            catalog.Problem += (message, exception) => problems.Add(message + " " + exception.Message);

            Assert.AreEqual(PublishedGameStatus.Unavailable, catalog.Lookup(GameId, V1).Status, "Not knowing must not look like 'not published'");
            Assert.AreEqual(1, problems.Count);
            StringAssert.Contains("feed is down", problems[0]);

            feed.Fails = null;

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(2, feed.Asked);
        }

        [Test]
        public void FeedThatGoesDown_AfterTheHashWasKnown_KeepsTheHash()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            catalog.Lookup(GameId, V1);
            clock.Now += TimeSpan.FromDays(365);
            feed.Fails = new IOException("feed is down");

            var published = catalog.Lookup(GameId, V1);

            Assert.AreEqual(PublishedGameStatus.Known, published.Status);
            Assert.AreEqual(FingerprintOf("one"), published.Fingerprint);
        }

        [Test]
        public void PackageThatIsNotAGame_IsNone_AndReported()
        {
            var feed = new Feed { NoDefinition = true }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });
            var problems = 0;
            catalog.Problem += (message, exception) => problems++;

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(1, problems);
        }

        [Test]
        public void VersionThatWasNotPublished_IsNotCalledSoAgain_WhenTheFeedFailsLater()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);

            // The answer is too old to go by, and the feed can't be asked again.
            clock.Now += catalog.UnknownVersionLifetime + TimeSpan.FromSeconds(1);
            feed.Fails = new IOException("feed is down");

            Assert.AreEqual(PublishedGameStatus.Unavailable, catalog.Lookup(GameId, V2).Status);
        }

        [Test]
        public void SecondFeed_IsAsked_WhenTheFirstDoesNotHaveTheGame()
        {
            var first = new Feed { Name = "first" };
            var second = new Feed { Name = "second" }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { first, second });

            Assert.AreEqual(FingerprintOf("one"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(1, first.Asked);
            Assert.AreEqual(1, second.Asked);
        }

        [Test]
        public void SecondFeed_StillAnswers_WhenTheFirstIsDown()
        {
            var first = new Feed { Name = "first", Fails = new IOException("down") };
            var second = new Feed { Name = "second" }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { first, second });

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
        }

        [Test]
        public void VersionMissingOnOneFeed_WhileAnotherIsDown_IsNotCalledUnpublished()
        {
            var first = new Feed { Name = "first" }.Publish(GameId, V1, "one");
            var second = new Feed { Name = "second", Fails = new IOException("down") };
            var catalog = new PublishedGameCatalog(new[] { first, second });

            // The version may well be on the feed that is down, so this is not an answer.
            Assert.AreEqual(PublishedGameStatus.Unavailable, catalog.Lookup(GameId, V2).Status);
        }

        [Test]
        public void NoFeeds_IsNone()
        {
            var catalog = new PublishedGameCatalog(new IPublishedGameSource[0]);

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
        }

        [Test]
        public void SlowFeed_IsNotWaitedForLongerThanAsked_AndTheAnswerIsThereForTheNextTry()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V1, "one");
                var catalog = new PublishedGameCatalog(new[] { feed });

                var first = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 1, TimeSpan.FromSeconds(10)));

                var impatient = catalog.LookupAsync(GameId, V1, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(impatient.Wait(TimeSpan.FromSeconds(10)), "The lookup must give up waiting");
                Assert.AreEqual(PublishedGameStatus.Unavailable, impatient.Result.Status, "A feed that was asked and is too slow can't be reached. That is not 'not published'");

                // Another table of the same game is asked for while the download still runs.
                var second = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                gate.Set();

                Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, second.Result.Status);
                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, first.Result.Status);
                Assert.AreEqual(1, feed.Asked, "One download serves them all");

                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
                Assert.AreEqual(1, feed.Asked);
            }
        }

        [Test]
        public void LookupAsync_AnswerInTime_IsTheAnswer()
        {
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });

            var lookup = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));

            Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(10)));
            Assert.AreEqual(FingerprintOf("one"), lookup.Result.Fingerprint);
        }

        [Test]
        public void ManyTablesAtOnce_ShareOneDownload()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V1, "one");
                var catalog = new PublishedGameCatalog(new[] { feed });

                var lookups = Enumerable.Range(0, 8)
                    .Select(_ => catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30)))
                    .ToArray();
                gate.Set();

                Assert.IsTrue(Task.WaitAll(lookups, TimeSpan.FromSeconds(10)));
                Assert.IsTrue(lookups.All(x => x.Result.Status == PublishedGameStatus.Known));
                Assert.AreEqual(1, feed.Asked);
            }
        }

        [Test]
        public void OnlyAFewLookupsRunAtOnce_AndTheOthersWaitTheirTurn()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate };
                var versions = Enumerable.Range(1, 5).Select(x => new Version(x, 0, 0, 0)).ToArray();
                foreach (var version in versions) feed.Publish(GameId, version, "version " + version);
                var catalog = new PublishedGameCatalog(new[] { feed }, null, null, 2);

                var lookups = versions.Select(x => catalog.LookupAsync(GameId, x, TimeSpan.FromSeconds(30))).ToArray();

                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 2, TimeSpan.FromSeconds(10)));
                Thread.Sleep(300);
                Assert.AreEqual(2, Volatile.Read(ref feed.Asked), "The feed is asked by two lookups at a time");
                Assert.IsFalse(lookups.Any(x => x.IsCompleted), "The others wait. They are not answered with a guess");

                gate.Set();

                Assert.IsTrue(Task.WaitAll(lookups, TimeSpan.FromSeconds(10)));
                for (var i = 0; i < versions.Length; i++)
                {
                    Assert.AreEqual(FingerprintOf("version " + versions[i]), lookups[i].Result.Fingerprint);
                }
                Assert.AreEqual(5, feed.Asked);
            }
        }

        private static readonly Version V10 = new Version(1, 0, 0, 0);
        private static readonly Version V11 = new Version(1, 1, 0, 0);
        private static readonly Version V12 = new Version(1, 2, 0, 0);

        private static PublishedVersions Others(PublishedGameCatalog catalog, Version version, double seconds = 30)
        {
            var lookup = catalog.LookupOtherVersionsAsync(GameId, version, TimeSpan.FromSeconds(seconds));
            Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(20)));
            return lookup.Result;
        }

        [Test]
        public void OtherVersions_AreThoseWithTheSameFirstNumber_WithoutTheTablesOwn()
        {
            var feed = new Feed().Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1").Publish(GameId, V12, "1.2").Publish(GameId, V2, "2.0");
            var catalog = new PublishedGameCatalog(new[] { feed });

            var others = Others(catalog, V11);

            CollectionAssert.AreEqual(new[] { V10, V12 }, others.Versions.ToArray(), "A game server lets in players whose first number is the table's");

            string fingerprint;
            Assert.IsTrue(others.TryGet(new Version(1, 2), out fingerprint));
            Assert.AreEqual(FingerprintOf("1.2"), fingerprint);
            Assert.IsFalse(others.TryGet(V11, out fingerprint), "The table's own version is passed on its own");
            Assert.IsFalse(others.TryGet(V2, out fingerprint));
        }

        [Test]
        public void OtherVersions_TheFeedIsAskedWhichVersionsThereAre_OnceInAWhile()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(1, Others(catalog, V10).Count);
            Assert.AreEqual(1, Others(catalog, V10).Count);
            Assert.AreEqual(1, feed.Listed, "The next table of the game does not ask again");
            Assert.AreEqual(1, feed.Asked, "And what was worked out is kept");

            // A new version comes out. Tables that open a little later know it.
            feed.Publish(GameId, V12, "1.2");
            clock.Now += catalog.VersionListLifetime + TimeSpan.FromSeconds(1);

            CollectionAssert.AreEqual(new[] { V11, V12 }, Others(catalog, V10).Versions.ToArray());
            Assert.AreEqual(2, feed.Listed);
            Assert.AreEqual(2, feed.Asked, "Only the new version was downloaded");
        }

        [Test]
        public void OtherVersions_WhenTheFeedIsDown_AreTheOnesWorkedOutBefore()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
            Assert.AreEqual(1, Others(catalog, V10).Count);

            feed.Fails = new IOException("down");
            feed.ListFails = new IOException("down");
            clock.Now += TimeSpan.FromDays(30);

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
            CollectionAssert.AreEqual(new[] { V11 }, Others(catalog, V10).Versions.ToArray());
        }

        [Test]
        public void OtherVersions_AreNotWaitedForLongerThanAsked_AndTheNextTableHasThem()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1");
                var catalog = new PublishedGameCatalog(new[] { feed });

                Assert.AreEqual(0, Others(catalog, V10, 0.05).Count, "The table opens without them");
                Assert.AreEqual(0, Others(catalog, V10, 0).Count, "No time left means no waiting at all");

                gate.Set();

                Assert.IsTrue(SpinWait.SpinUntil(() => Others(catalog, V10, 5).Count == 1, TimeSpan.FromSeconds(10)),
                    "The lookup carried on");
                Assert.AreEqual(1, feed.Asked, "One download");
            }
        }

        [Test]
        public void OtherVersions_AVersionThatCannotBeUsed_IsLeftOut()
        {
            var feed = new Feed().Publish(GameId, V10, "1.0");
            var broken = new Feed { Name = "second feed", NoDefinition = true }.Publish(GameId, V11, "1.1");
            var catalog = new PublishedGameCatalog(new[] { feed, broken });

            Assert.AreEqual(0, Others(catalog, V10).Count);
        }

        [Test]
        public void LookupStillWaitingForItsTurn_IsBusy_AndGetsItsAnswerLater()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V1, "one").Publish(GameId, V2, "two");
                var catalog = new PublishedGameCatalog(new[] { feed }, null, null, 1);

                // One lookup has the only turn. Nobody has found the feed slow so far.
                var first = Task.Run(() => catalog.Lookup(GameId, V1));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 1, TimeSpan.FromSeconds(10)));

                var waiting = catalog.LookupAsync(GameId, V2, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(waiting.Wait(TimeSpan.FromSeconds(10)), "The lookup must give up waiting");
                Assert.AreEqual(PublishedGameStatus.Busy, waiting.Result.Status, "Waiting in line is not a feed that can't be reached");
                Assert.AreEqual(1, Volatile.Read(ref feed.Asked), "The feed was not asked about it yet");

                gate.Set();

                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(SpinWait.SpinUntil(() => catalog.LookupAsync(GameId, V2, TimeSpan.FromSeconds(5)).Result.Status == PublishedGameStatus.Known, TimeSpan.FromSeconds(10)),
                    "The lookup carried on, so the next try has the answer");
                Assert.AreEqual(2, feed.Asked);
            }
        }

        [Test]
        public void LookupWaitingBehindAFeedThatIsTooSlow_IsUnavailable_NotBusy()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V1, "one").Publish(GameId, V2, "two");
                var catalog = new PublishedGameCatalog(new[] { feed }, null, null, 1);

                var first = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 1, TimeSpan.FromSeconds(10)));

                // A host gives up on the lookup that is at the feed: the feed is too slow.
                var slow = catalog.LookupAsync(GameId, V1, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(slow.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Unavailable, slow.Result.Status);

                // The line behind it is not moving because of the feed, so trying again in a
                // moment would not help the next host either.
                var behind = catalog.LookupAsync(GameId, V2, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(behind.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Unavailable, behind.Result.Status);

                gate.Set();

                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, first.Result.Status);
                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V2).Status);
            }
        }

        [Test]
        public void FeedThatAnswersAgain_EndsTheTrouble()
        {
            using (var gate = new ManualResetEventSlim(true))
            {
                var feed = new Feed { Gate = gate, Fails = new IOException("down") }.Publish(GameId, V1, "one").Publish(GameId, V2, "two");
                var catalog = new PublishedGameCatalog(new[] { feed }, null, null, 1);

                Assert.AreEqual(PublishedGameStatus.Unavailable, catalog.Lookup(GameId, V1).Status);

                // The feed is back, and answers a lookup.
                feed.Fails = null;
                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);

                // From here on a lookup that waits for its turn is waiting, nothing worse.
                gate.Reset();
                var third = new Version(3, 0, 0, 0);
                feed.Publish(GameId, third, "three");
                var atTheFeed = Task.Run(() => catalog.Lookup(GameId, V2));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 3, TimeSpan.FromSeconds(10)));

                var waiting = catalog.LookupAsync(GameId, third, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(waiting.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Busy, waiting.Result.Status);

                gate.Set();
                Assert.IsTrue(atTheFeed.Wait(TimeSpan.FromSeconds(10)));
            }
        }
    }
}
