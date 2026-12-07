using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SecretaryGadget.Tests
{
    /// <summary>選択肢の設定画面で保存する前のチェック。</summary>
    [TestClass]
    public class CallMenuTests
    {
        private static CallMenuEntry Row(string label, string path) => new CallMenuEntry { Label = label, Path = path };

        [TestMethod]
        public void FindProblem_NullWhenAllRowsAreFine()
        {
            Assert.IsNull(CallMenuEntry.FindProblem(new List<CallMenuEntry> { Row("本日の予定", "@schedule"), Row("箱庭", @"C:\tools\open.ps1"), Row("タイマー", " @Timer ") }));
            Assert.IsNull(CallMenuEntry.FindProblem(new List<CallMenuEntry>()));
        }

        [TestMethod]
        public void FindProblem_StopAllIsAKnownBuiltin()
        {
            Assert.IsNull(CallMenuEntry.FindProblem(new List<CallMenuEntry> { Row("一括停止", "@stopall") }));
        }

        [TestMethod]
        public async System.Threading.Tasks.Task LaunchHidden_RunsBatchAndWaitsForIt()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "secgad-hidden-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                // 空白を含むフォルダでも動くこと・終わるまで待つこと(待たないと out.txt がまだ無い)
                string spaced = System.IO.Path.Combine(dir, "a b");
                System.IO.Directory.CreateDirectory(spaced);
                string bat = System.IO.Path.Combine(spaced, "stop.bat");
                string output = System.IO.Path.Combine(dir, "out.txt");
                System.IO.File.WriteAllText(bat, "@echo off\r\necho %1 > \"" + output + "\"\r\n");
                var entry = new CallMenuEntry { Label = "t", Path = bat, Arguments = "done" };
                Assert.IsNull(await entry.LaunchHiddenAsync());
                Assert.IsTrue(System.IO.File.Exists(output));
                StringAssert.Contains(System.IO.File.ReadAllText(output), "done");
                var missing = new CallMenuEntry { Label = "無い", Path = System.IO.Path.Combine(dir, "nothing.bat") };
                Assert.IsNotNull(await missing.LaunchHiddenAsync());
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }

        [TestMethod]
        public void FindProblem_EmptyLabel()
        {
            var problem = CallMenuEntry.FindProblem(new List<CallMenuEntry> { Row("A", "@timer"), Row("  ", "x.exe") });
            Assert.AreEqual(1, problem!.Value.Index);
            StringAssert.Contains(problem.Value.Message, "2行目の表示名");
        }

        [TestMethod]
        public void FindProblem_EmptyPath()
        {
            var problem = CallMenuEntry.FindProblem(new List<CallMenuEntry> { Row("A", "") });
            Assert.AreEqual(0, problem!.Value.Index);
            StringAssert.Contains(problem.Value.Message, "起動するもの");
        }

        [TestMethod]
        public void FindProblem_UnknownBuiltin()
        {
            var problem = CallMenuEntry.FindProblem(new List<CallMenuEntry> { Row("A", "@hakoniwa") });
            StringAssert.Contains(problem!.Value.Message, "@hakoniwa");
        }

        [TestMethod]
        public void Serialize_DoesNotWriteComputedProperties()
        {
            string json = System.Text.Json.JsonSerializer.Serialize(Row("A", "@timer"));
            Assert.IsFalse(json.Contains("IsBuiltin"));
            Assert.IsFalse(json.Contains("BuiltinName"));
        }
    }
}
