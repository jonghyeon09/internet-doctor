using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using InternetDoctor.Model;

namespace InternetDoctor.Fixing
{
    /// <summary>여러 명령으로 된 DNS 변경. 읽기와 명령 실행은 부르는 쪽이 준다.</summary>
    internal static class DnsChange
    {
        /// <summary>한 종류(ipv4·ipv6)를 바꾸는 netsh 인수들. servers가 null이면 자동. 주소는 해석을 거친 값이어야 한다.</summary>
        internal static IReadOnlyList<string> Arguments(string family, int index, string[]? servers)
        {
            string name = "name=" + index.ToString(CultureInfo.InvariantCulture);
            if (servers == null) return new[] { $"interface {family} set dnsservers {name} source=dhcp" };
            return servers.Select((address, i) => i == 0
                ? $"interface {family} set dnsservers {name} source=static address={address} register=primary validate=no"
                : $"interface {family} add dnsservers {name} address={address} index={(i + 1).ToString(CultureInfo.InvariantCulture)} validate=no").ToList();
        }

        /// <summary>달라지는 종류만 바꾼다(IPv6가 꺼진 어댑터에서는 ipv6 명령이 실패한다). 실패하면 손댄 종류를 처음 상태로 돌려놓는다.</summary>
        internal static void Run(int index, Func<DnsConfig, RestoreDns> targetFor, Func<DnsConfig> read, Action<string> netsh, StateCheck check)
        {
            var (before, target, original) = SettingChange.BeforeAnyChange(() =>
            {
                var now = read();
                var wanted = targetFor(now);
                return (now, wanted, RestoreDns.Capture(wanted.AdapterId, now)); // 되돌릴 수 없는 상태면 시작하지 않는다
            });

            var undo = new List<IReadOnlyList<string>>();
            void Change(string family, string[]? to, string[]? from)
            {
                undo.Add(Arguments(family, index, from));
                foreach (var args in Arguments(family, index, to)) netsh(args);
            }

            SettingChange.Run(
                () =>
                {
                    if (!target.IsV4StateOf(before)) Change("ipv4", target.V4, original.V4);
                    if (!target.IsV6StateOf(before)) Change("ipv6", target.V6, original.V6);
                },
                () => target.IsStateOf(read()),
                () => { foreach (var family in undo) TryAll(family, netsh); },
                () => original.IsStateOf(read()),
                check);
        }

        static void TryAll(IEnumerable<string> commands, Action<string> netsh)
        {
            try { foreach (var args in commands) netsh(args); }
            catch (Exception) { } // 다른 종류도 돌려놓아야 한다. 돌아갔는지는 다시 읽어 확인한다
        }
    }
}
