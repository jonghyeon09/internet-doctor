using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using T = InternetDoctor.Ui.Copy.Details;

namespace InternetDoctor.Ui
{
    internal sealed record DetailRow(string Name, string Value);
    internal sealed record DetailGroup(string Title, IReadOnlyList<DetailRow> Rows);

    /// <summary>모든 측정값. 주소, 장치 이름, 프록시 서버는 넣지 않는다.</summary>
    internal sealed class DetailsModel
    {
        public DetailsModel(Report r, FixRun? fix)
        {
            IsWifiDenied = r.Data.Pc.Adapter?.IsWifi == true && r.Data.Pc.Wifi?.AccessDenied == true;
            var groups = new List<DetailGroup>();
            if (fix != null) Add(groups, T.GroupFix, fix.Results.Select(x => new DetailRow(Copy.Subject(x.Id), T.Change(x))));
            Add(groups, T.GroupScan, Scan(r));
            Add(groups, T.GroupPath, new[]
            {
                new DetailRow(T.Gateway, T.Ping(r.Data.Path.Gateway)), new DetailRow(T.IspHop, T.Ping(r.Data.Path.IspHop)), new DetailRow(T.Anchor, T.Ping(r.Data.Path.Anchor)),
            });
            Add(groups, T.GroupDns, new[] { new DetailRow(T.CurrentDns, T.Dns(r.Data.Dns.Current)) }
                .Concat(r.Data.Dns.Candidates.Select(c => new DetailRow(T.DnsName(c.Key), T.Dns(c))))
                .Concat(Proof(T.NamesResolve, r.Data.NamesResolve)));
            Add(groups, T.GroupSites, r.Data.Sites.Select(s => new DetailRow(s.Host, s.ConnectMs == null ? T.NoReply : T.Ms(s.ConnectMs))));
            Add(groups, T.GroupPc, Settings(r.Data.Pc).Concat(Proof(T.WebWorks, r.Data.WebWorks)));
            Groups = groups;
        }

        public IReadOnlyList<DetailGroup> Groups { get; }
        /// <summary>위치 권한이 없어 신호를 읽지 못했을 때만 권한 설정 링크를 보인다.</summary>
        public bool IsWifiDenied { get; }

        /// <summary>죽은 서버를 찾았을 때만 재는 값이라, 없으면 줄도 없다.</summary>
        static IEnumerable<DetailRow> Proof(string name, bool? works) => works is bool w ? new[] { new DetailRow(name, T.Works(w)) } : new DetailRow[0];

        static void Add(List<DetailGroup> groups, string title, IEnumerable<DetailRow> rows)
        {
            var list = rows.ToList();
            if (list.Count > 0) groups.Add(new DetailGroup(title, list));
        }

        static IEnumerable<DetailRow> Scan(Report r)
        {
            var adapter = r.Data.Pc.Adapter;
            yield return new DetailRow(T.TakenAt, r.TakenAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            yield return new DetailRow(T.Connection, adapter == null ? T.Unknown : adapter.IsWifi ? T.Wifi : T.Wired);
            yield return new DetailRow(T.Link, T.Mbps(adapter?.LinkMbps > 0 ? adapter.LinkMbps : (double?)null));
            if (adapter?.IsWifi == true)
            {
                yield return new DetailRow(T.Signal, T.Percent(r.Data.Pc.Wifi?.SignalPercent));
                yield return new DetailRow(T.Band, T.Band24(r.Data.Pc.Wifi?.Is24GHz));
            }
            if (r.Downloads.Count > 1)
                for (int i = 0; i < r.Downloads.Count; i++) yield return new DetailRow($"{T.Download} {i + 1}", T.Mbps(r.Downloads[i]));
            else yield return new DetailRow(T.Download, T.Mbps(r.Data.DownloadMbps));
            yield return new DetailRow(T.Usage, T.Mbps(r.Data.Pc.UsageMbps));
        }

        static IEnumerable<DetailRow> Settings(PcState pc)
        {
            yield return new DetailRow(T.Vpn, pc.VpnActive ? T.On : T.Off);
            yield return new DetailRow(T.Proxy, T.ProxyState(pc.Proxy));
            yield return new DetailRow(T.AutoTuning, T.Level(pc.AutoTuning.Level));
            yield return new DetailRow(T.Sharing, T.Mbps(pc.Sharing.UploadMbps));
        }
    }
}
