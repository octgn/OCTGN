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
        public void KnownHash_IsRemembered_ThenFetchedAgainAfterItsLifetime()
        {
            var clock = new Clock();
            var feed = new Feed().Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed }, clock.Read);

            catalog.Lookup(GameId, V1);
            clock.Now += catalog.KnownLifetime - TimeSpan.FromSeconds(1);
            catalog.Lookup(GameId, V1);
            Assert.AreEqual(1, feed.Asked);

            // The publisher replaces the package without changing its version.
            feed.Publish(GameId, V1, "one, changed");
            clock.Now += TimeSpan.FromSeconds(2);

            Assert.AreEqual(FingerprintOf("one, changed"), catalog.Lookup(GameId, V1).Fingerprint);
            Assert.AreEqual(2, feed.Asked);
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
        public void FeedThatCannotBeRead_IsNone_AndIsAskedAgainNextTime()
        {
            var feed = new Feed { Fails = new IOException("feed is down") }.Publish(GameId, V1, "one");
            var catalog = new PublishedGameCatalog(new[] { feed });
            var problems = new List<string>();
            catalog.Problem += (message, exception) => problems.Add(message + " " + exception.Message);

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status, "Not knowing must not look like 'not published'");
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
            clock.Now += catalog.KnownLifetime + TimeSpan.FromSeconds(1);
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

            // The version may well be on the feed that is down. Refusing the table would be wrong.
            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V2).Status);
        }

        [Test]
        public void NoFeeds_IsNone()
        {
            var catalog = new PublishedGameCatalog(new IPublishedGameSource[0]);

            Assert.AreEqual(PublishedGameStatus.None, catalog.Lookup(GameId, V1).Status);
        }

        [Test]
        public void SlowFeed_DoesNotHoldTheTableUp_AndTheAnswerIsThereForTheNextTable()
        {
            using (var gate = new ManualResetEventSlim(false))
            {
                var feed = new Feed { Gate = gate }.Publish(GameId, V1, "one");
                var catalog = new PublishedGameCatalog(new[] { feed });

                var impatient = catalog.LookupAsync(GameId, V1, TimeSpan.FromMilliseconds(50));
                Assert.IsTrue(impatient.Wait(TimeSpan.FromSeconds(10)), "The lookup must give up waiting");
                Assert.AreEqual(PublishedGameStatus.None, impatient.Result.Status);

                // Another table of the same game is asked for while the download still runs.
                var second = catalog.LookupAsync(GameId, V1, TimeSpan.FromSeconds(30));
                gate.Set();

                Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(PublishedGameStatus.Known, second.Result.Status);
                Assert.AreEqual(1, feed.Asked, "One download serves both");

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
    }
}
