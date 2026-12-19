using System;
using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Judging;
using InternetDoctor.Model;

namespace InternetDoctor.Ui
{
    /// <summary>구간 선의 모양. 색이 없어도 구별된다.</summary>
    internal enum LineKind { Normal, Slow, Broken, Unknown, Waiting, Measuring, Measured }

    /// <summary>구간 지도에서 안내가 붙는 자리.</summary>
    internal enum Place { Pc, PcRouter, RouterIsp, IspSite, Site }

    internal sealed record SegmentItem(string Name, string Word, LineKind Line)
    {
        /// <summary>이 구간 옆에 적는 안내.</summary>
        public IReadOnlyList<AdviceItem> Advice { get; init; } = new AdviceItem[0];
        /// <summary>확인할 수 없는 까닭. 그런 구간이 여럿이어도 한 곳에만 적는다.</summary>
        public string? Comment { get; init; }
        /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
        public string SpokenName => $"{Name}: {Word}";
    }

    /// <summary>이 프로그램이 바꾸지 않는 일의 안내. App은 앱 사용량 안내에만 있다.</summary>
    internal sealed record AdviceItem(string Title, string Body, Place Place, AppFinder? App = null);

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
            Advice = Explain(r, app).ToList();
            UnknownNote = ExplainUnknown(r);
            var unknown = Order.Where(s => r.Segments[s] == SegmentStatus.Unknown).ToList();
            // "앞 구간이 느려서"라는 까닭은 느린 구간 뒤에, "PC 문제를 해결하고"는 PC 문제 때문에 판정하지 못한 공유기-통신사 구간에 적는다
            var explained = (UnknownNote == Copy.UnknownAfterSlow ? unknown.Where(s => s > Order.First(x => r.Segments[x] == SegmentStatus.Slow))
                : UnknownNote == Copy.UnknownAfterPcProblem ? unknown.Where(s => s == Segment.RouterIsp) : unknown).Take(1).ToList();
            Segments = Order.Select(s => new SegmentItem(Copy.SegmentName(s), Copy.StatusWord(r.Segments[s]), Shape(r.Segments[s]))
            {
                Advice = At(On(s)),
                Comment = explained.Contains(s) ? UnknownNote : null,
            }).ToList();
            Fixes = r.Problems.Where(p => p.CanFix).Select(p => new FixItem(p, Copy.Fixable(p, r.Data), Cautions(p, r), selectionChanged)).ToList();
            FixGroup = Copy.FixGroup(Fixes.Count);
            Speed = r.Overall == Overall.Offline ? null : Copy.Speed(r.Data.DownloadMbps); // 인터넷이 안 된다면서 속도를 말하지 않는다
        }

        public string Headline { get; }
        public IReadOnlyList<SegmentItem> Segments { get; }
        /// <summary>안내 전부. 화면에는 자리마다 나누어 보인다.</summary>
        public IReadOnlyList<AdviceItem> Advice { get; }
        public IReadOnlyList<AdviceItem> PcAdvice => At(Place.Pc);
        public IReadOnlyList<AdviceItem> SiteAdvice => At(Place.Site);
        public IReadOnlyList<FixItem> Fixes { get; }
        public string FixGroup { get; }
        public string? Speed { get; }
        public string? UnknownNote { get; }

        IReadOnlyList<AdviceItem> At(Place place) => Advice.Where(a => a.Place == place).ToList();

        static Place On(Segment segment) => segment switch
        {
            Segment.PcRouter => Place.PcRouter,
            Segment.RouterIsp => Place.RouterIsp,
            _ => Place.IspSite,
        };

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
            foreach (var s in Order.Where(s => r.Segments[s] == SegmentStatus.Broken)) yield return Item(Copy.Broken(s, r.Data.Pc), On(s));
            foreach (var p in nearRouter) yield return Item(Copy.Guide(p, r), Place.PcRouter);
            foreach (var s in Order.Where(s => r.Segments[s] == SegmentStatus.Slow))
                if (s != Segment.PcRouter || nearRouter.Count == 0) yield return Item(Copy.Slow(s, r), On(s));
            foreach (var p in guides.Except(nearRouter))
            {
                var item = Item(Copy.Guide(p, r), Place.Pc);
                yield return p.Id == ProblemId.AppUsage ? item with { App = app } : item;
            }
            if (r.SlowSite != null) yield return Item(Copy.SlowSite(r.SlowSite), Place.Site);
        }

        static AdviceItem Item(Note note, Place place) => new AdviceItem(note.Title, note.Body, place);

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
