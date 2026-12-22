using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class VerificationTextTests
    {
        private static readonly string Table = "1:" + new string('a', 64);
        private static readonly string Other = "1:" + new string('b', 64);

        [Test]
        public void TableNotice_UnknownMode_SaysNothing()
        {
            // An old server never says how it verifies, and the client shouldn't make something up.
            Assert.IsNull(VerificationText.TableNotice(TableVerification.Unknown));
        }

        [Test]
        public void TableNotice_HostComparison_SaysThereIsNoPublishedVersionToCheckAndWhatIsComparedInstead()
        {
            var notice = VerificationText.TableNotice(TableVerification.Host);

            StringAssert.Contains("can't be checked against a published version", notice);
            StringAssert.Contains("host's copy", notice);
            StringAssert.Contains("can't show whose copy was changed", notice);
        }

        [Test]
        public void TableNotice_DeveloperTable_IsLoud()
        {
            var notice = VerificationText.TableNotice(TableVerification.Developer);

            StringAssert.StartsWith("DEVELOPER MODE TABLE", notice);
            StringAssert.Contains("not verified", notice);
        }

        [Test]
        public void TableNotice_PublishedCheck_SaysWhatIsCheckedAgainst()
        {
            StringAssert.Contains("published version", VerificationText.TableNotice(TableVerification.Published));
        }

        [Test]
        public void Player_BeforeTheServerSaidAnything_HasNoBadge()
        {
            Assert.IsNull(VerificationText.PlayerBadge(TableVerification.Host, Table, null, false, false));
            Assert.IsNull(VerificationText.PlayerDetail(TableVerification.Host, Table, null, false, false, "Ann", false));
        }

        [Test]
        public void Player_SameFilesAsTheHost_HasNoBadge()
        {
            Assert.IsNull(VerificationText.PlayerBadge(TableVerification.Host, Table, Table, false, false));
            Assert.IsNull(VerificationText.PlayerDetail(TableVerification.Host, Table, Table, false, false, "Ann", false));
        }

        [Test]
        public void Player_DifferentFilesFromTheHost_SaysItWasComparedWithTheHost()
        {
            Assert.AreEqual("Differs from host", VerificationText.PlayerBadge(TableVerification.Host, Table, Other, false, false));

            var detail = VerificationText.PlayerDetail(TableVerification.Host, Table, Other, false, false, "Ann", false);
            StringAssert.StartsWith("Ann's game files", detail);
            StringAssert.Contains("the host's copy", detail);
            StringAssert.Contains("not with a published version of the game", detail);
            StringAssert.Contains("doesn't show whose copy was changed", detail);
        }

        [Test]
        public void Player_NoHashAtAll_CountsAsDifferent()
        {
            Assert.AreEqual("Differs from host", VerificationText.PlayerBadge(TableVerification.Host, Table, string.Empty, false, false));
        }

        [Test]
        public void LocalPlayer_DifferentFilesFromTheHost_IsToldInTheSecondPerson()
        {
            var detail = VerificationText.PlayerDetail(TableVerification.Host, Table, Other, false, false, "Ann", true);

            StringAssert.StartsWith("Your game files", detail);
        }

        [Test]
        public void Host_WhoseFilesChangedSinceTheTableOpened_IsNotComparedWithThemselves()
        {
            Assert.AreEqual("Files changed", VerificationText.PlayerBadge(TableVerification.Host, Table, Other, false, true));

            var detail = VerificationText.PlayerDetail(TableVerification.Host, Table, Other, false, true, "Ann", false);
            StringAssert.Contains("no longer the same as when the table opened", detail);
        }

        [Test]
        public void Player_WithAnotherVersionOfThePublishedGame_IsNotMarked()
        {
            // The server lets in only players whose files are published ones. A player who
            // differs from the table there has another published version of the game.
            Assert.IsNull(VerificationText.PlayerBadge(TableVerification.Published, Table, Other, false, false));
            Assert.IsNull(VerificationText.PlayerDetail(TableVerification.Published, Table, Other, false, false, "Ann", false));
        }

        [TestCase(TableVerification.Developer)]
        [TestCase(TableVerification.Host)]
        [TestCase(TableVerification.Published)]
        [TestCase(TableVerification.Unknown)]
        public void Player_InDeveloperMode_IsAlwaysMarked(TableVerification mode)
        {
            Assert.AreEqual("Developer mode", VerificationText.PlayerBadge(mode, Table, Table, true, false));
            StringAssert.Contains("developer mode", VerificationText.PlayerDetail(mode, Table, Table, true, false, "Ann", false));
        }

        [Test]
        public void DeveloperTable_NormalPlayers_AreNotCompared()
        {
            Assert.IsNull(VerificationText.PlayerBadge(TableVerification.Developer, Table, Other, false, false));
        }

        [Test]
        public void NothingPlayersRead_MentionsHashesOrFingerprints()
        {
            var texts = new List<string>();
            foreach (TableVerification mode in Enum.GetValues(typeof(TableVerification)))
            {
                texts.Add(VerificationText.TableNotice(mode));
                foreach (var player in new[] { Table, Other, string.Empty })
                foreach (var devMode in new[] { false, true })
                foreach (var isHost in new[] { false, true })
                foreach (var isLocal in new[] { false, true })
                {
                    texts.Add(VerificationText.PlayerBadge(mode, Table, player, devMode, isHost));
                    texts.Add(VerificationText.PlayerDetail(mode, Table, player, devMode, isHost, "Ann", isLocal));
                }
            }

            var language = Octgn.Library.Localization.L.D;
            texts.Add(language.ServerMessage__NoGameFingerprint);
            texts.Add(language.ServerMessage__DeveloperModeNotAllowed);
            texts.Add(VerificationText.GameFilesChangedWhileLoading);
            texts.Add(VerificationText.GameFilesUnreadableWhileLoading);

            foreach (var text in texts.Where(x => x != null))
            {
                StringAssert.DoesNotContain("hash", text.ToLowerInvariant());
                StringAssert.DoesNotContain("fingerprint", text.ToLowerInvariant());
            }
        }

        [Test]
        public void UnknownMode_NobodyIsCompared()
        {
            Assert.IsNull(VerificationText.PlayerBadge(TableVerification.Unknown, string.Empty, Other, false, false));
        }
    }
}
