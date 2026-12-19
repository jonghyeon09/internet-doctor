using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Tests.Scanning
{
    /// <summary>호출 순서·횟수·겹침을 기록하는 가짜 측정. 각 측정은 (몇 번째 호출인지)로 값을 정한다.</summary>
    internal sealed class FakeProbes : IProbes
    {
        public readonly List<string> Calls = new List<string>();
        public readonly List<PcState> PcSeenByPath = new List<PcState>();
        public int MaxActive;
        int active;

        public Func<int, PcState> Pc = _ => throw new InvalidOperationException("Pc not set");
        public Func<int, PathMeasure> Path = _ => throw new InvalidOperationException("Path not set");
        public Func<int, DnsMeasure> Dns = _ => throw new InvalidOperationException("Dns not set");
        public Func<int, IReadOnlyList<SiteMeasure>> Sites = _ => throw new InvalidOperationException("Sites not set");
        public Func<int, double?> Download = _ => throw new InvalidOperationException("Download not set");
        public Func<int, bool?> Names = _ => throw new InvalidOperationException("Names not set");
        public Func<int, bool?> Web = _ => throw new InvalidOperationException("Web not set");
        /// <summary>측정이 시작될 때 부르는 후크(이름, 토큰). 취소 시험에서 멈춰 세우는 데 쓴다.</summary>
        public Func<string, CancellationToken, Task>? Gate;

        public int Count(string name) { int n = 0; foreach (var c in Calls) if (c == name) n++; return n; }

        public static FakeProbes From(Measurements m, params double?[] downloads)
        {
            var p = new FakeProbes
            {
                Pc = _ => m.Pc, Path = _ => m.Path, Dns = _ => m.Dns, Sites = _ => m.Sites, Names = _ => m.NamesResolve, Web = _ => m.WebWorks,
            };
            p.Download = i => downloads.Length == 0 ? m.DownloadMbps : downloads[Math.Min(i, downloads.Length - 1)];
            return p;
        }

        async Task<T> Run<T>(string name, Func<int, T> f, CancellationToken ct)
        {
            int index = Count(name);
            Calls.Add(name);
            int now = Interlocked.Increment(ref active);
            MaxActive = Math.Max(MaxActive, now);
            try
            {
                if (Gate != null) await Gate(name, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
                return f(index);
            }
            finally { Interlocked.Decrement(ref active); }
        }

        public Task<PcState> ReadPcAsync(CancellationToken ct) => Run("Pc", Pc, ct);
        public Task<PathMeasure> MeasurePathAsync(PcState pc, CancellationToken ct) { PcSeenByPath.Add(pc); return Run("Path", Path, ct); }
        public Task<DnsMeasure> MeasureDnsAsync(PcState pc, CancellationToken ct) => Run("Dns", Dns, ct);
        public Task<IReadOnlyList<SiteMeasure>> MeasureSitesAsync(CancellationToken ct) => Run("Sites", Sites, ct);
        public Task<double?> MeasureDownloadAsync(CancellationToken ct) => Run("Download", Download, ct);
        public Task<bool?> NamesResolveAsync(CancellationToken ct) => Run("Names", Names, ct);
        public Task<bool?> WebWorksAsync(CancellationToken ct) => Run("Web", Web, ct);
    }
}
