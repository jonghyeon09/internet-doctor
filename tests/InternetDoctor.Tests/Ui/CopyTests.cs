using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Scanning;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class CopyTests
    {
        static readonly string[] Banned = { "DNS", "프록시", "TCP", "ms" };

        public static IEnumerable<object[]> Headlines() => new[]
        {
            new object[] { Reports.SlowRouter(true), "PC와 공유기 사이가 느려요" },
            new object[] { Reports.SlowIsp(), "공유기와 통신사 사이가 느려요" },
            new object[] { Reports.SlowSites(), "통신사와 사이트 사이가 느려요" },
            new object[] { Reports.Fixable(), "고치면 좋을 점을 찾았어요" },
            new object[] { Reports.Healthy(), "정상이에요" },
            new object[] { Reports.Unknown(), "찾은 문제가 없어요" },
            new object[] { Reports.DeadDns(), "PC 설정 때문에 인터넷이 안 돼요" },
            new object[] { Reports.DeadProxy(), "PC 설정 때문에 인터넷이 안 돼요" },
            new object[] { Reports.DeadDns(true), "고치면 좋을 점을 찾았어요" },
            new object[] { Reports.DeadDns(null), "고치면 좋을 점을 찾았어요" },
            new object[] { Reports.DeadProxy(true), "고치면 좋을 점을 찾았어요" },
            new object[] { Reports.DeadProxy(null), "고치면 좋을 점을 찾았어요" },
            new object[] { Reports.Offline(true), "인터넷이 끊겨 있어요" },
        };

        [Theory, MemberData(nameof(Headlines), DisableDiscoveryEnumeration = true)]
        internal void Headline(Report report, string expected) => Assert.Equal(expected, Copy.Headline(report));

        /// <summary>정말 안 되는 것을 확인했을 때만 인터넷이나 주소 찾기가 안 된다고 한다. 아니면 서버가 답하지 않는다고만 한다.</summary>
        [Theory, InlineData(true), InlineData(null)]
        public void A_dead_server_that_stops_nothing_is_not_called_an_outage(bool? works)
        {
            var managed = Reports.DeadDns(works).Data;
            foreach (var r in new[] { Reports.DeadDns(works), Reports.DeadProxy(works), Reports.Of(managed with { Pc = managed.Pc with { IsManaged = true } }) })
            {
                var texts = Texts(Model(r)).ToList();
                Assert.Contains(texts, t => t.Contains("서버가 답하지 않아요"));
                Assert.DoesNotContain(texts, t => t.Contains("안 돼요") || t.Contains("찾지 못하고") || t.Contains("끊"));
            }
            Assert.Contains(Texts(Model(Reports.DeadDns())), t => t == "사이트 주소를 찾지 못하고 있어요");
        }

        static ResultModel Model(Report r) => new ResultModel(r, new AppFinder(), () => { });

        /// <summary>객체 안의 글자를 모두 모은다. 화면에 그대로 보이는 모델에만 쓴다.</summary>
        static IEnumerable<string> Texts(object? value)
        {
            if (value == null || value is ValueType || value is Delegate) yield break;
            if (value is string text) { yield return text; yield break; }
            if (value is IEnumerable list) { foreach (var t in list.Cast<object>().SelectMany(Texts)) yield return t; yield break; }
            foreach (var p in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
                foreach (var t in Texts(p.GetValue(value))) yield return t;
        }

        static IEnumerable<FixResult> AllResults() =>
            from id in new[] { ProblemId.Dns, ProblemId.Proxy, ProblemId.AutoTuning, ProblemId.UpdateSharing }
            from outcome in (Outcome[])Enum.GetValues(typeof(Outcome))
            from values in new[] { (null, null), ("84 ms", "12 ms"), ("84 ms", null), ("12 ms", "84 ms"), ("40 Mbps", "93 Mbps"), ("93 Mbps", "40 Mbps"), ((string?)null, "0 ms") }
            from isDead in id == ProblemId.Dns && outcome == Outcome.NoChange ? new[] { false, true } : new[] { false }
            select new FixResult(id, outcome, values.Item1, values.Item2, isDead);

        static IEnumerable<UndoState> Loads() => Files().Select(f => Runs.State(f)).Concat(Files().Select(f => Runs.State(f, _ => false)));

        static IEnumerable<UndoLoad> Files() => new[]
        {
            Runs.Undo(), Runs.Undo(ProblemId.Dns, ProblemId.Proxy), Runs.Unconfirmed(ProblemId.Dns, ProblemId.Proxy, ProblemId.AutoTuning, ProblemId.UpdateSharing),
            new UndoLoad(new UndoEntry[0], true), new UndoLoad(new UndoEntry[0], false, true),
        };

        static IEnumerable<string> FriendTexts()
        {
            foreach (var f in typeof(Copy).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(string)))
                yield return (string)f.GetValue(null)!;
            foreach (ScanStage s in Enum.GetValues(typeof(ScanStage))) yield return Copy.Stage(s);
            foreach (ProblemId id in Enum.GetValues(typeof(ProblemId))) yield return Copy.Subject(id);
            yield return Copy.UndoAvailable(2);
            foreach (var load in Loads()) foreach (var t in Texts(AfterModel.ForFix(Runs.Of(), load))) yield return t;
            yield return Copy.AppSpeed(3.21);
            foreach (int n in new[] { 0, 1, 4 }) yield return Copy.FixButton(n);
            foreach (var r in Reports.All()) foreach (var t in Texts(Model(r))) yield return t;
            foreach (var load in Loads())
                foreach (var result in AllResults())
                    foreach (var (offline, wasOnline) in new[] { (false, true), (true, true), (true, false) })
                        foreach (var check in (UndoCheck[])Enum.GetValues(typeof(UndoCheck)))
                        {
                            var run = new FixRun(false, false, offline, new[] { result }, new[] { (result.Id, check) }, wasOnline);
                            foreach (var t in Texts(AfterModel.ForFix(run, load)).Concat(Texts(AfterModel.ForUndo(run, load)))) yield return t;
                        }
        }

        [Fact]
        public void Friend_facing_copy_has_no_jargon()
        {
            var texts = FriendTexts().Distinct().ToList();
            Assert.True(texts.Count > 130, $"only {texts.Count} texts were checked");
            Assert.DoesNotContain(texts, t => Banned.Any(b => t.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0));
            Assert.DoesNotContain(texts, string.IsNullOrWhiteSpace);
        }

        /// <summary>단추가 없는 화면에서 되돌리기를 누르라고 하지 않는다.</summary>
        [Fact]
        public void No_text_asks_for_an_undo_button_that_is_not_shown()
        {
            int checkedStates = 0;
            foreach (var load in Loads().Where(l => l.Ready.Count == 0))
                foreach (var result in AllResults())
                    foreach (var (offline, wasOnline) in new[] { (false, true), (true, true), (true, false) })
                        foreach (var check in new[] { UndoCheck.ChangedElsewhere, UndoCheck.AdapterMissing })
                        {
                            var run = new FixRun(false, false, offline, new[] { result }, new[] { (result.Id, check) }, wasOnline);
                            foreach (var after in new[] { AfterModel.ForFix(run, load), AfterModel.ForUndo(run, load) })
                            {
                                checkedStates++;
                                Assert.False(after.IsUndoAdvised);
                                Assert.DoesNotContain(Texts(after), t => t != Copy.UndoFinished && (t.Replace("되돌리기 기록", "").Contains("되돌리기") && !t.Contains("되돌리기 전 값") || t.Contains("되돌려 볼까")));
                            }
                        }
            Assert.True(checkedStates > 1000);
        }

        /// <summary>고친 뒤 "좋아졌어요"라는 말은 좋아진 것이 확인됐을 때만 나온다.</summary>
        [Fact]
        public void Only_a_confirmed_improvement_is_called_better()
        {
            foreach (var result in AllResults())
                foreach (var load in Loads())
                {
                    var texts = Texts(AfterModel.ForFix(Runs.Of(result), load)).ToList();
                    Assert.Equal(result.Outcome == Outcome.Improved, texts.Any(t => t.Contains("좋아졌어요")));
                    Assert.DoesNotContain(Texts(AfterModel.ForUndo(Runs.Of(result), load)), t => t.Contains("좋아졌어요"));
                }
        }

        [Fact]
        public void Each_outcome_has_its_own_word_and_sentence()
        {
            var outcomes = ((Outcome[])Enum.GetValues(typeof(Outcome))).Select(o => Runs.Item(ProblemId.Dns, o, "84 ms", "80 ms")).ToList();
            Assert.Equal(outcomes.Count, outcomes.Select(Copy.OutcomeWord).Distinct().Count());
            Assert.Equal(outcomes.Count, outcomes.Select(r => Copy.OutcomeSentence(r, false)).Distinct().Count());
        }

        [Theory]
        [InlineData(ProblemId.Dns, "84 ms", "12 ms", "사이트 주소를 전보다 약 7배 빨리 찾아요.")]
        [InlineData(ProblemId.Dns, null, "12 ms", "사이트 주소를 전보다 잘 찾아요.")]
        [InlineData(ProblemId.Dns, "84 ms", "0 ms", "사이트 주소를 전보다 잘 찾아요.")]
        [InlineData(ProblemId.AutoTuning, "45 Mbps", "93 Mbps", "내려받기 속도가 약 45메가에서 93메가로 빨라졌어요.")]
        [InlineData(ProblemId.Proxy, null, null, "막혀 있던 웹 사이트가 이제 열려요.")]
        internal void Improvement_in_plain_words(ProblemId id, string? before, string? after, string expected) =>
            Assert.Equal(expected, Copy.OutcomeSentence(Runs.Item(id, Outcome.Improved, before, after), false));

        [Theory]
        [InlineData(ProblemId.Dns, "20 ms", "90 ms", "더 느려졌어요")]
        [InlineData(ProblemId.Dns, "20 ms", "21 ms", "차이가 없어요")]
        [InlineData(ProblemId.AutoTuning, "90 Mbps", "40 Mbps", "더 느려졌어요")]
        [InlineData(ProblemId.AutoTuning, "90 Mbps", "95 Mbps", "차이가 없어요")]
        internal void A_worse_measurement_is_not_called_the_same(ProblemId id, string before, string after, string word) =>
            Assert.Equal(word, Copy.OutcomeWord(Runs.Item(id, Outcome.NoChange, before, after)));

        [Fact]
        public void Failed_says_unchanged_only_when_that_is_known()
        {
            var failed = Runs.Item(ProblemId.Dns, Outcome.Failed);
            Assert.Contains("전과 같아요", AfterModel.ForFix(Runs.Of(failed), Runs.State(Runs.Undo())).Items.Single().Sentence);
            Assert.Contains("확인하지 못했어요", AfterModel.ForFix(Runs.Of(failed), Runs.State(Runs.Unconfirmed(ProblemId.Dns))).Items.Single().Sentence);
            Assert.Contains("확인하지 못했어요", AfterModel.ForFix(Runs.Of(failed), Runs.State(Runs.Unreadable)).Items.Single().Sentence);
        }
    }
}
