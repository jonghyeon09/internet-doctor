using System;
using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Judging;
using InternetDoctor.Model;

namespace InternetDoctor.Ui
{
    /// <summary>구간 선의 모양. 색이 없어도 구별된다.</summary>
    internal enum LineKind { Normal, Slow, Broken, Unknown, Waiting, Measuring, Measured }

    internal sealed record SegmentItem(string Name, string Word, LineKind Line)
    {
        /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
        public string SpokenName => $"{Name}: {Word}";
    }

    /// <summary>이 프로그램이 바꾸지 않는 일의 안내. App은 앱 사용량 안내에만 있다.</summary>
    internal sealed record AdviceItem(string Title, string Body, bool IsWarning, AppFinder? App = null);

    /// <summary>고칠 수 있는 문제 하나와 골랐는지.</summary>
    internal sealed class FixItem : Observable
    {
        readonly Action _changed;
        bool _isChecked;

        public FixItem(Problem problem, Note note, IReadOnlyList<string> cautions, Action changed)
        {
            Id = problem.Id;
            Title = note.Title;
            Body = note.Body;
            Cautions = cautions;
            _isChecked = problem.CheckedByDefault;
            _changed = changed;
        }

        public ProblemId Id { get; }
        public string Title { get; }
        public string Body { get; }
        public IReadOnlyList<string> Cautions { get; }
        /// <summary>화면 읽기 프로그램이 이름 다음에 읽는 설명.</summary>
        public string HelpText => string.Join(" ", new[] { Body }.Concat(Cautions));
        public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) _changed(); } }
    }

    /// <summary>결과 화면에 보일 내용. Report를 문구로 바꾸기만 하고 다시 판정하지 않는다.</summary>
    internal sealed class ResultModel
    {
        static readonly Segment[] Order = { Segment.PcRouter, Segment.RouterIsp, Segment.IspSite };

        public ResultModel(Report r, AppFinder app, Action selectionChanged)
        {
            Headline = Copy.Headline(r);
            Segments = Order.Select(s => new SegmentItem(Copy.SegmentName(s), Copy.StatusWord(r.Segments[s]), Shape(r.Segments[s]))).ToList();
            Advice = Explain(r, app).ToList();
            Fixes = r.Problems.Where(p => p.CanFix).Select(p => new FixItem(p, Copy.Fixable(p, r.Data), Cautions(p, r), selectionChanged)).ToList();
            FixGroup = Copy.FixGroup(Fixes.Count);
            Speed = r.Overall == Overall.Offline ? null : Copy.Speed(r.Data.DownloadMbps); // 인터넷이 안 된다면서 속도를 말하지 않는다
            UnknownNote = ExplainUnknown(r);
        }

        public string Headline { get; }
        public IReadOnlyList<SegmentItem> Segments { get; }
        public IReadOnlyList<AdviceItem> Advice { get; }
        public IReadOnlyList<FixItem> Fixes { get; }
        public string FixGroup { get; }
        public string? Speed { get; }
        public string? UnknownNote { get; }

        static LineKind Shape(SegmentStatus status) => status switch
        {
            SegmentStatus.Normal => LineKind.Normal,
            SegmentStatus.Slow => LineKind.Slow,
            SegmentStatus.Broken => LineKind.Broken,
            _ => LineKind.Unknown,
        };

        /// <summary>제목이 말하는 구간의 안내가 먼저 오고, 같은 구간을 두 번 설명하지 않는다.</summary>
        static IEnumerable<AdviceItem> Explain(Report r, AppFinder app)
        {
            var guides = r.Problems.Where(p => !p.CanFix && p.Id != ProblemId.SlowSegment).ToList();
            var nearRouter = guides.Where(p => p.Id == ProblemId.Wifi || p.Id == ProblemId.Cable).ToList();
            foreach (var s in Order.Where(s => r.Segments[s] == SegmentStatus.Broken)) yield return Warning(Copy.Broken(s, r.Data.Pc));
            foreach (var p in nearRouter) yield return Warning(Copy.Guide(p, r));
            foreach (var s in Order.Where(s => r.Segments[s] == SegmentStatus.Slow))
                if (s != Segment.PcRouter || nearRouter.Count == 0) yield return Warning(Copy.Slow(s, r));
            foreach (var p in guides.Except(nearRouter))
            {
                var item = Warning(Copy.Guide(p, r));
                yield return p.Id == ProblemId.AppUsage ? item with { App = app } : item;
            }
            if (r.SlowSite != null) yield return Warning(Copy.SlowSite(r.SlowSite)) with { IsWarning = false };
        }

        static AdviceItem Warning(Note note) => new AdviceItem(note.Title, note.Body, true);

        static IReadOnlyList<string> Cautions(Problem p, Report r)
        {
            var list = new List<string>();
            var dns = r.Data.Pc.Adapter?.Dns;
            if (p.Id == ProblemId.Dns && r.Data.Pc.IsLaptop) list.Add(Copy.LaptopAddressServer);
            if (p.Id == ProblemId.Dns && (dns?.V4Manual == true || dns?.V6Manual == true)) list.Add(Copy.ManualAddressServer);
            // 검사 때 두 번 재지 못했으면 고친 뒤에도 재지 않는다
            if (p.Id == ProblemId.AutoTuning && OutcomeJudge.Average(r.Downloads) != null) list.Add(Copy.RemeasureData);
            return list;
        }

        static string? ExplainUnknown(Report r)
        {
            if (r.Overall == Overall.Offline || !r.Segments.Values.Contains(SegmentStatus.Unknown)) return null;
            bool pcFirst = r.Segments[Segment.RouterIsp] == SegmentStatus.Unknown && r.Data.DownloadMbps < Thresholds.MinDownloadMbps
                && Conditions.AnyOtherCause(r.Data, r.Segments[Segment.PcRouter] == SegmentStatus.Slow);
            if (pcFirst) return Copy.UnknownAfterPcProblem;
            bool afterSlow = Order.SkipWhile(s => r.Segments[s] != SegmentStatus.Slow).Any(s => r.Segments[s] == SegmentStatus.Unknown);
            return afterSlow ? Copy.UnknownAfterSlow : Copy.UnknownOrdinary;
        }
    }
}
