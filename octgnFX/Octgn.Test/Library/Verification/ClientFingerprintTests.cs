using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class ClientFingerprintTests
    {
        private static readonly string Hash = new string('0', 62) + "af";

        [Test]
        public void TryCreate_FormatAndHash_GivesOneComparableValue()
        {
            Assert.IsTrue(ClientFingerprint.TryCreate("1", Hash, false, out var fingerprint));

            Assert.AreEqual("1", fingerprint.Format);
            Assert.AreEqual(Hash, fingerprint.Hash);
            Assert.IsFalse(fingerprint.DevMode);
            Assert.AreEqual("1:" + Hash, fingerprint.Value);
        }

        [Test]
        public void TryCreate_CurrentManifestFormat_IsAccepted()
        {
            Assert.IsTrue(ClientFingerprint.TryCreate(GameManifest.CurrentFormat, GameManifest.HashBytes(new byte[0]), true, out var fingerprint));
            Assert.IsTrue(fingerprint.DevMode);
        }

        [Test]
        public void TryCreate_NoHash_IsAcceptedWithAnEmptyValue()
        {
            // A client that couldn't hash its files still gets to say so.
            Assert.IsTrue(ClientFingerprint.TryCreate("1", string.Empty, false, out var fingerprint));
            Assert.AreEqual(string.Empty, fingerprint.Value);
        }

        [TestCase(null, TestName = "TryCreate_NullFormat_IsRefused")]
        [TestCase("", TestName = "TryCreate_EmptyFormat_IsRefused")]
        [TestCase("123456789", TestName = "TryCreate_LongFormat_IsRefused")]
        [TestCase("1:", TestName = "TryCreate_FormatWithSeparator_IsRefused")]
        [TestCase("A", TestName = "TryCreate_UppercaseFormat_IsRefused")]
        [TestCase("1 ", TestName = "TryCreate_FormatWithSpace_IsRefused")]
        public void TryCreate_BadFormat(string format)
        {
            Assert.IsFalse(ClientFingerprint.TryCreate(format, Hash, false, out var fingerprint));
            Assert.IsNull(fingerprint);
        }

        [Test]
        public void TryCreate_BadHash_IsRefused()
        {
            ClientFingerprint fingerprint;

            Assert.IsFalse(ClientFingerprint.TryCreate("1", null, false, out fingerprint), "null");
            Assert.IsFalse(ClientFingerprint.TryCreate("1", Hash.Substring(1), false, out fingerprint), "too short");
            Assert.IsFalse(ClientFingerprint.TryCreate("1", Hash + "0", false, out fingerprint), "too long");
            Assert.IsFalse(ClientFingerprint.TryCreate("1", Hash.ToUpperInvariant(), false, out fingerprint), "uppercase");
            Assert.IsFalse(ClientFingerprint.TryCreate("1", new string('g', 64), false, out fingerprint), "not hex");
            Assert.IsFalse(ClientFingerprint.TryCreate("1", new string('0', 63) + "\n", false, out fingerprint), "control character");
            Assert.IsNull(fingerprint);
        }

        [Test]
        public void Matches_SameValue_IsTrue()
        {
            Assert.IsTrue(ClientFingerprint.Matches("1:" + Hash, "1:" + Hash));
        }

        [Test]
        public void Matches_DifferentHashOrFormat_IsFalse()
        {
            Assert.IsFalse(ClientFingerprint.Matches("1:" + Hash, "1:" + new string('1', 64)));
            Assert.IsFalse(ClientFingerprint.Matches("1:" + Hash, "2:" + Hash), "The same hash under other rules is not the same files");
        }

        [Test]
        public void Matches_EmptyOnEitherSide_IsFalse()
        {
            Assert.IsFalse(ClientFingerprint.Matches(string.Empty, string.Empty), "Two unknowns are not a match");
            Assert.IsFalse(ClientFingerprint.Matches("1:" + Hash, string.Empty));
            Assert.IsFalse(ClientFingerprint.Matches(null, "1:" + Hash));
        }
    }
}
