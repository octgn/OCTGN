using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class PublishedVersionsTests
    {
        private static readonly string HashA = new string('a', 64);
        private static readonly string HashB = new string('b', 64);

        private static PublishedGame Known(string hash)
        {
            PublishedGame published;
            Assert.IsTrue(PublishedGame.TryKnown("1:" + hash, out published));
            return published;
        }

        private static KeyValuePair<Version, PublishedGame> Entry(string version, PublishedGame published)
        {
            return new KeyValuePair<Version, PublishedGame>(new Version(version), published);
        }

        [Test]
        public void None_HasNothing_AndNothingToPass()
        {
            string fingerprint;
            Assert.AreEqual(0, PublishedVersions.None.Count);
            Assert.IsFalse(PublishedVersions.None.TryGet(new Version(1, 0), out fingerprint));
            Assert.IsNull(PublishedVersions.None.ToArgument());
        }

        [Test]
        public void ShortAndLongFormOfAVersion_AreTheSameVersion()
        {
            var versions = new PublishedVersions(new[] { Entry("1.1", Known(HashA)) });

            string fingerprint;
            Assert.IsTrue(versions.TryGet(new Version(1, 1, 0, 0), out fingerprint));
            Assert.AreEqual("1:" + HashA, fingerprint);
            Assert.IsTrue(versions.TryGet(new Version(1, 1), out fingerprint));
            Assert.IsFalse(versions.TryGet(new Version(1, 1, 0, 1), out fingerprint));
            Assert.IsFalse(versions.TryGet(null, out fingerprint));
        }

        [Test]
        public void OnlyKnownPublishedCopies_AreKept()
        {
            var versions = new PublishedVersions(new[]
            {
                Entry("1.1", Known(HashA)),
                Entry("1.2", PublishedGame.UnknownVersion),
                Entry("1.3", PublishedGame.None),
                Entry("1.4", PublishedGame.Unavailable),
                Entry("1.5", PublishedGame.Busy),
            });

            CollectionAssert.AreEqual(new[] { new Version(1, 1, 0, 0) }, versions.Versions.ToArray());
        }

        [Test]
        public void WhatIsPassedToTheGameServer_ReadsBackTheSame()
        {
            var versions = new PublishedVersions(new[] { Entry("1.2", Known(HashB)), Entry("1.1", Known(HashA)) });

            var argument = versions.ToArgument();
            Assert.AreEqual("1.1.0.0=1:" + HashA + ",1.2.0.0=1:" + HashB, argument);
            StringAssert.DoesNotContain(" ", argument, "It is one argument on a command line");

            PublishedVersions read;
            Assert.IsTrue(PublishedVersions.TryParseArgument(argument, out read));
            Assert.AreEqual(argument, read.ToArgument());
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        public void NothingPassed_ReadsAsNone(string argument)
        {
            PublishedVersions read;
            Assert.IsTrue(PublishedVersions.TryParseArgument(argument, out read));
            Assert.AreEqual(0, read.Count);
        }

        [TestCase("1.1")]
        [TestCase("1.1=")]
        [TestCase("=1:aaaa")]
        [TestCase("one=1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [TestCase("1.1=unknown")]
        [TestCase("1.1=1:short")]
        [TestCase("1.1=1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa,")]
        public void WhatCannotBeRead_IsNotHalfRead(string argument)
        {
            PublishedVersions read;
            Assert.IsFalse(PublishedVersions.TryParseArgument(argument, out read));
            Assert.AreEqual(0, read.Count, "A list that is damaged vouches for nothing");
        }

        [Test]
        public void MoreVersionsThanAGameServerIsHanded_KeepsTheNewest()
        {
            var many = Enumerable.Range(0, PublishedVersions.MaxVersions + 10)
                .Select(x => Entry("1." + x, Known(HashA)));

            var versions = new PublishedVersions(many);

            string fingerprint;
            Assert.AreEqual(PublishedVersions.MaxVersions, versions.Count);
            Assert.IsFalse(versions.TryGet(new Version(1, 0), out fingerprint));
            Assert.IsTrue(versions.TryGet(new Version(1, PublishedVersions.MaxVersions + 9), out fingerprint));
        }
    }
}
