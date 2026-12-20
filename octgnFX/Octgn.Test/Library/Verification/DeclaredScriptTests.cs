using NUnit.Framework;
using Octgn.Library.Verification;

namespace Octgn.Test.Library.Verification
{
    [TestFixture]
    public class DeclaredScriptTests
    {
        [TestCase("Scripts/actions.py")]
        [TestCase("scripts\\actions.py")]
        [TestCase("/Scripts/actions.py", Description = "A slash in front has always meant the game folder")]
        [TestCase("\\Scripts\\actions.py")]
        [TestCase("actions.py")]
        [TestCase("Scripts/Actions.PY")]
        [TestCase("Scripts/./actions.py")]
        [TestCase("Scripts//actions.py")]
        [TestCase("Scripts/my actions.v2.py")]
        [TestCase("Scripts/.hidden/actions.py")]
        public void AllowsPythonFilesInsideTheGameFolder(string declaredPath) {
            Assert.IsTrue(DeclaredScript.IsAllowed(declaredPath));
        }

        [TestCase("Scripts/actions.txt")]
        [TestCase("Scripts/actions")]
        [TestCase("Scripts/actions.py.txt")]
        [TestCase("Scripts/actions.pyc")]
        [TestCase("Scripts/actions.py ", Description = "Not the .py extension")]
        [TestCase("Scripts/actions.py.")]
        public void RefusesFilesThatAreNotPython(string declaredPath) {
            Assert.IsFalse(DeclaredScript.IsAllowed(declaredPath));
        }

        [TestCase("../shared/actions.py")]
        [TestCase("..\\shared\\actions.py")]
        [TestCase("Scripts/../../shared/actions.py")]
        [TestCase("Scripts/../actions.py", Description = "Stays inside, but there is no reason to write it")]
        [TestCase("/../shared/actions.py")]
        [TestCase(".../shared/actions.py")]
        [TestCase(".. /shared/actions.py")]
        [TestCase("Scripts ./actions.py")]
        [TestCase("C:/games/actions.py")]
        [TestCase("C:actions.py")]
        [TestCase("Scripts/actions.py:hidden.py", Description = "A second stream of the file")]
        public void RefusesPathsThatCanLeaveTheGameFolder(string declaredPath) {
            Assert.IsFalse(DeclaredScript.IsAllowed(declaredPath));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("Scripts/act\0ions.py")]
        [TestCase("Scripts/act\nions.py")]
        public void RefusesWhatIsNotAPath(string declaredPath) {
            Assert.IsFalse(DeclaredScript.IsAllowed(declaredPath));
        }

        [Test]
        public void TheRule_SaysNothingTechnical() {
            StringAssert.DoesNotContain("hash", DeclaredScript.Rule.ToLowerInvariant());
            StringAssert.DoesNotContain("fingerprint", DeclaredScript.Rule.ToLowerInvariant());
        }
    }
}
