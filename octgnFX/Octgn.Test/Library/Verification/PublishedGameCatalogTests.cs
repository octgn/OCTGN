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
            private readonly HashSet<Version> _preReleases = new HashSet<Version>();

            public string Name { get; set; } = "test feed";
            // How often a package was asked for.
            public int Asked;
            // How often the list of the feed was read.
            public int Listed;
            // The feed is down: neither its list nor a package can be read.
            public Exception Fails;
            // Only packages can't be read.
            public Exception DownloadFails;
            public bool NoDefinition;
            // Holds up the packages, all of them or those of GateOnly.
            public ManualResetEventSlim Gate;
            public Version[] GateOnly;
            // Holds up the list.
            public ManualResetEventSlim ListGate;
            // What the list says, when that is not what the feed has.
            public KeyValuePair<Guid, Version>[] StaleList;
            public Version LastVersion;

            public Feed Publish(Guid gameId, Version version, string script, bool preRelease = false)
            {
                lock (_games)
                {
                    if (!_games.ContainsKey(gameId)) _games[gameId] = new Dictionary<Version, string>();
                    _games[gameId][version] = script;
                    if (preRelease) _preReleases.Add(version); else _preReleases.Remove(version);
                }
                return this;
            }

            public IEnumerable<KeyValuePair<Guid, Version>> List()
            {
                Interlocked.Increment(ref Listed);

                if (ListGate != null) ListGate.Wait();
                if (Fails != null) throw Fails;
                if (StaleList != null) return StaleList;

                lock (_games)
                {
                    return _games.SelectMany(game => game.Value.Keys.Select(version => new KeyValuePair<Guid, Version>(game.Key, version))).ToArray();
                }
            }

            public bool TryFind(Guid gameId, Version version, out IEnumerable<KeyValuePair<string, Func<Stream>>> files, out bool preRelease)
            {
                Interlocked.Increment(ref Asked);
                LastVersion = version;
                files = null;
                preRelease = false;

                if (Gate != null && (GateOnly == null || GateOnly.Contains(version))) Gate.Wait();
                if (Fails != null) throw Fails;
                if (DownloadFails != null) throw DownloadFails;

                lock (_games)
                {
                    Dictionary<Version, string> versions;
                    if (!_games.TryGetValue(gameId, out versions)) return false;

                    // Like a real feed, which has 1.2 when it is asked for 1.2.0.0.
                    foreach (var published in versions)
                    {
                        if (PublishedGameCatalog.Normalize(published.Key) != PublishedGameCatalog.Normalize(version)) continue;

                        files = Package(published.Value, NoDefinition);
                        preRelease = _preReleases.Contains(published.Key);
                    }

                    return true;
                }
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
            var feed = new Feed().Publish(GameId, new Version(1, 2), "one");
            var catalog = new PublishedGameCatalog(new[] { feed });

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, new Version(1, 2, 0, 0)).Status, "The feed lists it as 1.2");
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
            Assert.AreEqual(1, feed.Listed);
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
                Assert.AreEqual(0, down.Listed);
            }
            finally
            {
                System.IO.File.Delete(file);
            }
        }

        [Test]
        public void GameThatIsNotOnAnyFeed_IsNone_UntilTheListIsReadAgain()
        {
            var clock = new Clock();
            var feed = new Feed();
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(1, feed.Listed);
            Assert.AreEqual(0, feed.Asked, "The list says it is not there, so no package is asked for");

            feed.Publish(GameId, V1, "one");
            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status, "The list is kept for a while");

            clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(2, feed.Listed);
        }

        [Test]
        public void MadeUpGames_AreAnsweredFromTheList_WithoutAskingTheFeed()
        {
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }) { HostLookupLimit = 2 };

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);

            // Somebody asks for tables of games that don't exist, as fast as they can.
            for (var i = 0; i < 500; i++)
            {
                var lookup = catalog.LookupAsync(Guid.NewGuid(), V1, TimeSpan.Zero, "somebody");
                Assert.IsTrue(lookup.IsCompleted, "Answered on the spot");
                Assert.AreEqual(PublishedGameStatus.None, lookup.Result.Status);
            }

            Assert.AreEqual(1, feed.Listed, "The feed was not asked about any of them");
            Assert.AreEqual(1, feed.Asked);
        }

        [Test]
        public void VersionThatIsNotPublished_OfAGameThatIs_IsUnknownVersion()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(1, feed.Listed);
            Assert.AreEqual(0, feed.Asked);

            // It is published a moment later, and players host it soon after.
            feed.Publish(GameId, V2, "two");
            clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);

            Assert.AreEqual(FingerprintOf("two"), catalog.Lookup(GameId, V2).Fingerprint);
        }

        [Test]
        public void VersionTheListHas_AndTheFeedDoesNot_IsUnknownVersion_AndNotAskedForEveryTable()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            feed.StaleList = new[] { new KeyValuePair<Guid, Version>(GameId, V1), new KeyValuePair<Guid, Version>(GameId, V2) };
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(1, feed.Asked);

            clock.Now += catalog.UnknownVersionLifetime + TimeSpan.FromSeconds(1);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);
            Assert.AreEqual(2, feed.Asked);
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
            Assert.AreEqual(2, feed.Listed);
            Assert.AreEqual(1, feed.Asked);
        }

        [Test]
        public void PackageThatCannotBeDownloaded_IsUnavailable_AndIsAskedForAgainNextTime()
        {
            var feed = new Feed { DownloadFails = new IOException("download failed") }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });

            Assert.AreEqual(PublishedGameStatus.Unavailable, catalog.Lookup(GameId, V1).Status);

            feed.DownloadFails = null;

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(2, feed.Asked);
            Assert.AreEqual(1, feed.Listed, "The list was read, and is still good");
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
        public void PackageThatIsNotAGame_IsNone_AndReported_AndNotDownloadedForEveryTable()
        {
            var feed = new Feed { NoDefinition = true }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });
            var problems = 0;
            catalog.Problem += (message, exception) => problems++;

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
            Assert.AreEqual(1, problems);
            Assert.AreEqual(1, feed.Asked);
        }

        [Test]
        public void VersionThatWasNotPublished_IsNotCalledSoAgain_WhenTheFeedFailsLater()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.UnknownVersion, catalog.Lookup(GameId, V2).Status);

            // The list is too old to go by, and the feed can't be asked again.
            clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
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
            Assert.AreEqual(0, first.Asked, "Its list says it does not have the game");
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
        public void NoFeeds_StillAnswersFromTheIndex()
        {
            var index = new PublishedGameIndex();
            new PublishedGameCatalog(new[] { new Feed().Publish(GameId, V1, "one") }, null, index).Lookup(GameId, V1);

            // The feeds are taken out of the settings. What was worked out stays in use.
            var catalog = new PublishedGameCatalog(new IPublishedGameSource[0], null, index);

            Assert.AreEqual(FingerprintOf("one"), catalog.Lookup(GameId, V1).Fingerprint);
        }

        [Test]
        public void PreRelease_IsCheckedAgainst_ButNotKeptForGood()
        {
            var clock = new Clock();
            var index = new PublishedGameIndex();
            var feed = new Feed().Publish(GameId, V1, "the beta", true);
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read, index);

            Assert.AreEqual(FingerprintOf("the beta"), catalog.Lookup(GameId, V1).Fingerprint, "It is what players have for now");
            Assert.AreEqual(FingerprintOf("the beta"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(1, feed.Asked, "Not downloaded for every table");
            Assert.AreEqual(0, index.Count, "The final package may have other files");

            // The final package comes out, with other files.
            feed.Publish(GameId, V1, "the final package");
            clock.Now += catalog.PreReleaseLifetime + TimeSpan.FromSeconds(1);

            Assert.AreEqual(FingerprintOf("the final package"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(1, index.Count, "And that one is kept for good");

            clock.Now += TimeSpan.FromDays(365);
            Assert.AreEqual(FingerprintOf("the final package"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(2, feed.Asked);
        }

        [Test]
        public void OneHost_StartsOnlyAFewLookupsAMinute()
        {
            var clock = new Clock();
            var feed = new Feed { DownloadFails = new IOException("download failed") };
            var versions = Enumerable.Range(1, 8).Select(x => new Version(1, x, 0, 0)).ToArray();
            foreach (var version in versions) feed.Publish(GameId, version, "version " + version);
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read) { TroubleLifetime = TimeSpan.Zero };

            Func<Version, string, PublishedGameStatus> ask = (version, host) =>
            {
                var lookup = catalog.LookupAsync(GameId, version, TimeSpan.FromSeconds(30), host);
                Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(10)));
                return lookup.Result.Status;
            };

            for (var i = 0; i < 5; i++) Assert.AreEqual(PublishedGameStatus.Unavailable, ask(versions[i], "one host"));
            Assert.AreEqual(5, feed.Asked);

            Assert.AreEqual(PublishedGameStatus.Busy, ask(versions[5], "one host"), "The sixth within a minute is told to try again");
            Assert.AreEqual(5, feed.Asked, "And starts nothing");

            Assert.AreEqual(PublishedGameStatus.Unavailable, ask(versions[5], "another host"), "Each host counts for itself");
            Assert.AreEqual(6, feed.Asked);

            clock.Now += catalog.HostLookupWindow + TimeSpan.FromSeconds(1);

            Assert.AreEqual(PublishedGameStatus.Unavailable, ask(versions[6], "one host"), "A minute later the host may again");
            Assert.AreEqual(7, feed.Asked);
        }

        [Test]
        public void OneHost_OverTheLimit_IsToldToTryAgain_AlsoWhileTheFeedsAreInTrouble()
        {
            // "Unavailable" opens a table that is compared with its host. A host must not get
            // that for a version the feeds were never asked about by starting a few lookups first.
            var feed = new Feed { DownloadFails = new IOException("download failed") };
            var versions = Enumerable.Range(1, 6).Select(x => new Version(1, x, 0, 0)).ToArray();
            foreach (var version in versions) feed.Publish(GameId, version, "version " + version);
            var catalog = new PublishedGameCatalog(new[] { feed });

            Func<Version, string, PublishedGameStatus> ask = (version, host) =>
            {
                var lookup = catalog.LookupAsync(GameId, version, TimeSpan.FromSeconds(30), host);
                Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(10)));
                return lookup.Result.Status;
            };

            for (var i = 0; i < 5; i++) Assert.AreEqual(PublishedGameStatus.Unavailable, ask(versions[i], "one host"), "The feeds are in trouble");

            Assert.AreEqual(PublishedGameStatus.Busy, ask(versions[5], "one host"));
            Assert.AreEqual(5, feed.Asked);
        }

        [Test]
        public void OneHost_IsNeverHeldBack_ForGamesThatNeedNoLookup()
        {
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }) { HostLookupLimit = 1 };

            for (var i = 0; i < 20; i++)
            {
                var lookup = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30), "one host");
                Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, lookup.Result.Status, "Kept in the index after the first");

                lookup = catalog.LookupAsync(GameId, V2, TimeSpan.FromSeconds(30), "one host");
                Assert.IsTrue(lookup.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.UnknownVersion, lookup.Result.Status, "Answered by the list");
            }

            Assert.AreEqual(1, feed.Asked);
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
        public void FeedWhoseListHangs_IsUnavailable_AndSoIsTheLineBehindIt()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { ListGate = gate }.Publish(GameId, V1, "one").Publish(GameId, V2, "two");
                var catalog = new PublishedGameCatalog(new[] { feed }, null, null, 1);

                // One lookup has its turn and waits for the list of the feed.
                var patient = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Listed) == 1, TimeSpan.FromSeconds(10)));

                var first = catalog.LookupAsync(GameId, V1, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Unavailable, first.Result.Status, "The table opens, and its players are compared with the host");

                var behind = catalog.LookupAsync(GameId, V2, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(behind.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Unavailable, behind.Result.Status, "Nobody is told to try again in a moment while a feed hangs");

                var others = catalog.LookupOtherVersionsAsync(GameId, V1, TimeSpan.FromSeconds(30));
                Assert.IsTrue(others.Wait(TimeSpan.FromSeconds(10)), "A feed in trouble is not waited for");

                gate.Set();

                Assert.IsTrue(patient.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, patient.Result.Status);
                Assert.IsTrue(SpinWait.SpinUntil(() => catalog.LookupAsync(GameId, V2, TimeSpan.FromSeconds(5)).Result.Status == PublishedGameStatus.Known, TimeSpan.FromSeconds(10)));
                Assert.AreEqual(1, feed.Listed, "Everybody shared one read of the list");
            }
        }

        [Test]
        public void FeedWhoseListHangs_IsNotWaitedForTwice_AndAnotherFeedStillAnswers()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var hanging = new Feed { Name = "first", ListGate = gate };
                var healthy = new Feed { Name = "second" }.Publish(GameId, V1, "one").Publish(GameId, V2, "two");
                var catalog = new PublishedGameCatalog(new[] { hanging, healthy });

                // One lookup waits for the list of the first feed, for longer than a host can.
                var patient = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref hanging.Listed) == 1, TimeSpan.FromSeconds(10)));

                var first = catalog.LookupAsync(GameId, V1, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Unavailable, first.Result.Status);

                // The next one doesn't wait for that list, and finds what the other feed has.
                var second = catalog.LookupAsync(GameId, V2, TimeSpan.FromSeconds(30));
                Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)), "The list that hangs is not waited for a second time");
                Assert.AreEqual(FingerprintOf("two"), second.Result.Fingerprint, "One feed takes nothing away from what another has");

                gate.Set();

                Assert.IsTrue(patient.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(FingerprintOf("one"), patient.Result.Fingerprint);
                Assert.AreEqual(1, hanging.Listed, "Everybody shared one read of the list");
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
                Assert.AreEqual(1, feed.Listed);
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
        private static readonly Version V13 = new Version(1, 3, 0, 0);
        private static readonly Version V14 = new Version(1, 4, 0, 0);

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
        public void OtherVersions_TheListOfTheFeedIsRead_OnceInAWhile()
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
            clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);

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
            clock.Now += TimeSpan.FromDays(30);

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
            CollectionAssert.AreEqual(new[] { V11 }, Others(catalog, V10).Versions.ToArray());
        }

        [Test]
        public void OtherVersions_AFeedThatIsDown_TakesNothingAwayFromWhatAnotherFeedHas()
        {
            var down = new Feed { Name = "first", Fails = new IOException("down") };
            var healthy = new Feed { Name = "second" }.Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1").Publish(GameId, V12, "1.2");

            foreach (var feeds in new[] { new[] { down, healthy }, new[] { healthy, down } })
            {
                var catalog = new PublishedGameCatalog(feeds);

                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
                CollectionAssert.AreEqual(new[] { V11, V12 }, Others(catalog, V10).Versions.ToArray(),
                    "Players with these versions are let in, whichever feed is down");
            }
        }

        [Test]
        public void OtherVersions_AFeedThatIsDown_DoesNotStopTheWaitForTheListOfAnother()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var clock = new Clock();
                var down = new Feed { Name = "first", Fails = new IOException("down") };
                var healthy = new Feed { Name = "second" }.Publish(GameId, V10, "1.0");
                var catalog = new PublishedGameCatalog(new[] { down, healthy }, clock.Read) { TroubleLifetime = TimeSpan.FromMinutes(30) };

                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);

                // 1.1 comes out. The list of the feed that works is read again, and that takes a moment.
                healthy.Publish(GameId, V11, "1.1");
                clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
                healthy.ListGate = gate;

                var others = catalog.LookupOtherVersionsAsync(GameId, V10, TimeSpan.FromSeconds(30));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref healthy.Listed) == 2, TimeSpan.FromSeconds(10)));
                Assert.IsFalse(others.Wait(TimeSpan.FromMilliseconds(200)), "The list of the feed that works is waited for, although another feed is down");

                gate.Set();

                Assert.IsTrue(others.Wait(TimeSpan.FromSeconds(10)));
                CollectionAssert.AreEqual(new[] { V11 }, others.Result.Versions.ToArray());
            }
        }

        [Test]
        public void OtherVersions_AListThatIsTooSlowForThem_IsStillWaitedForByATable()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var clock = new Clock();
                var feed = new Feed().Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1");
                var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);

                // The list is read again, slowly. A table of 1.0 only waits a moment for its other versions.
                clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
                feed.ListGate = gate;
                Assert.AreEqual(0, Others(catalog, V10, 0.05).Count);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Listed) == 2, TimeSpan.FromSeconds(10)));

                // The table of another host, of a version that was not checked before, has
                // the time of a table, and waits for that same list.
                var table = catalog.LookupAsync(GameId, V11, TimeSpan.FromSeconds(30), "a host");
                Assert.IsFalse(table.Wait(TimeSpan.FromMilliseconds(200)), "It is not sent away because the list was too slow for somebody's other versions");

                gate.Set();

                Assert.IsTrue(table.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(FingerprintOf("1.1"), table.Result.Fingerprint);
                Assert.AreEqual(2, feed.Listed, "Everybody shared one read of the list");
            }
        }

        [Test]
        public void OtherVersions_APreRelease_IsStillOne_WhenTheFeedGoesDownAfterItsListRanOut()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1 beta", true);
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
            CollectionAssert.AreEqual(new[] { V11 }, Others(catalog, V10).Versions.ToArray());

            // The list is too old now, the pre-release is still remembered, and the feed is down.
            Assert.Less(catalog.FeedListLifetime, catalog.PreReleaseLifetime);
            clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
            feed.Fails = new IOException("down");

            CollectionAssert.AreEqual(new[] { V11 }, Others(catalog, V10).Versions.ToArray(),
                "Players with the pre-release are let in at a new table as long as it is remembered");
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
        public void OtherVersions_HaveALineOfTheirOwn_AndTakeNoTurnFromATable()
        {
            var otherGame = Guid.Parse("5d1b5f0c-4b0b-4d0a-9d55-0e3b4f1f6a11");

            using (var gate = new ManualResetEventSlim(false))
            {
                var slow = new Feed { Name = "first", Gate = gate }.Publish(GameId, V10, "1.0").Publish(GameId, V11, "1.1").Publish(GameId, V12, "1.2").Publish(GameId, V13, "1.3");
                slow.GateOnly = new[] { V11, V12, V13 };
                var fast = new Feed { Name = "second" }.Publish(otherGame, V1, "another game");
                // One table lookup at a time, so a single turn taken would show.
                var catalog = new PublishedGameCatalog(new[] { slow, fast }, null, null, 1);

                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
                Assert.AreEqual(0, Others(catalog, V10, 0.05).Count, "The other versions are being downloaded");

                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref slow.Asked) == 1 + PublishedGameCatalog.BackgroundLookups, TimeSpan.FromSeconds(10)));
                Thread.Sleep(300);
                Assert.AreEqual(1 + PublishedGameCatalog.BackgroundLookups, Volatile.Read(ref slow.Asked), "Only a few of them at a time");

                // A table of another game is asked for meanwhile, and is not kept waiting.
                var table = catalog.LookupAsync(otherGame, V1, TimeSpan.FromSeconds(30), "a host");
                Assert.IsTrue(table.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, table.Result.Status);

                gate.Set();

                Assert.IsTrue(SpinWait.SpinUntil(() => Others(catalog, V10, 5).Count == 3, TimeSpan.FromSeconds(10)));
            }
        }

        [Test]
        public void OtherVersion_ThatATableAsksFor_MovesToTheLineOfTheTables()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var clock = new Clock();
                var feed = new Feed { Gate = gate }.Publish(GameId, V10, "1.0").Publish(GameId, V12, "1.2").Publish(GameId, V13, "1.3");
                feed.GateOnly = new[] { V12, V13 };
                var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

                // Two downloads nobody waits for hang, and so both turns of their line are taken.
                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
                Assert.AreEqual(0, Others(catalog, V10, 0.05).Count);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 3, TimeSpan.FromSeconds(10)));

                // 1.1 comes out. The next table of 1.0 has it looked up, behind those two.
                feed.Publish(GameId, V11, "1.1");
                clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
                Assert.AreEqual(0, Others(catalog, V10, 1).Count);
                Assert.AreEqual(2, feed.Listed);
                Assert.AreEqual(3, Volatile.Read(ref feed.Asked), "It waits for its turn");

                // A host opens a table of 1.1.
                var table = catalog.LookupAsync(GameId, V11, TimeSpan.FromSeconds(30), "a host");
                Assert.IsTrue(table.Wait(TimeSpan.FromSeconds(10)), "It does not wait behind the downloads nobody waits for");
                Assert.AreEqual(FingerprintOf("1.1"), table.Result.Fingerprint);

                gate.Set();

                Assert.IsTrue(SpinWait.SpinUntil(() => Others(catalog, V10, 5).Count == 3, TimeSpan.FromSeconds(10)));
                Assert.AreEqual(4, feed.Asked, "Each version was downloaded once");
            }
        }

        [Test]
        public void OtherVersion_ThatAHostOverTheLimitAsksFor_StaysInItsLine()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var clock = new Clock();
                var feed = new Feed { Gate = gate }.Publish(GameId, V10, "1.0").Publish(GameId, V12, "1.2").Publish(GameId, V13, "1.3");
                feed.GateOnly = new[] { V12, V13 };
                var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read) { HostLookupLimit = 1 };

                // Two downloads nobody waits for hang, and 1.1 waits behind them.
                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V10).Status);
                Assert.AreEqual(0, Others(catalog, V10, 0.05).Count);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 3, TimeSpan.FromSeconds(10)));

                feed.Publish(GameId, V11, "1.1").Publish(GameId, V14, "1.4");
                clock.Now += catalog.FeedListLifetime + TimeSpan.FromSeconds(1);
                Assert.AreEqual(0, Others(catalog, V10, 1).Count);
                Assert.AreEqual(3, Volatile.Read(ref feed.Asked));

                // The host's one lookup of this minute moves 1.4 over to the line of the tables.
                var first = catalog.LookupAsync(GameId, V14, TimeSpan.FromSeconds(30), "a host");
                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(FingerprintOf("1.4"), first.Result.Fingerprint);

                // Moving 1.1 over would be a second one.
                var second = catalog.LookupAsync(GameId, V11, TimeSpan.FromSeconds(30), "a host");
                Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Busy, second.Result.Status, "Over the limit a host is told to try again");
                Assert.AreEqual(4, Volatile.Read(ref feed.Asked), "And 1.1 stays where it was");

                // Another host is not held back by that.
                var other = catalog.LookupAsync(GameId, V11, TimeSpan.FromSeconds(30), "another host");
                Assert.IsTrue(other.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(FingerprintOf("1.1"), other.Result.Fingerprint);

                gate.Set();
            }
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
                var third = new Version(3, 0, 0, 0);
                feed.Publish(GameId, third, "three");
                Assert.AreEqual(PublishedGameStatus.Known, catalog.Lookup(GameId, V1).Status);

                // From here on a lookup that waits for its turn is waiting, nothing worse.
                gate.Reset();
                var atTheFeed = Task.Run(() => catalog.Lookup(GameId, V2));
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Asked) == 2, TimeSpan.FromSeconds(10)));

                var waiting = catalog.LookupAsync(GameId, third, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(waiting.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Busy, waiting.Result.Status);

                gate.Set();
                Assert.IsTrue(atTheFeed.Wait(TimeSpan.FromSeconds(10)));
            }
        }
    }
}
