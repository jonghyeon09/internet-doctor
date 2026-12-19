using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using InternetDoctor.Fixing;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>변경에 쓰는 조각만 값으로 확인한다. WindowsSettings.Apply는 어떤 시험에서도 부르지 않는다.</summary>
    public class WindowsSettingsTests
    {
        static readonly string System32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");

        [Fact]
        public void Netsh_starts_hidden_from_the_full_system_path()
        {
            var info = Netsh.StartInfo("interface ipv4 show dnsservers");
            Assert.Equal(Path.Combine(System32, "netsh.exe"), info.FileName, ignoreCase: true);
            Assert.Equal("interface ipv4 show dnsservers", info.Arguments);
            Assert.False(info.UseShellExecute);
            Assert.True(info.CreateNoWindow);
        }

        static ProcessStartInfo Harmless(string exe, string args) =>
            new ProcessStartInfo(Path.Combine(System32, exe), args) { UseShellExecute = false, CreateNoWindow = true };

        [Fact]
        public void Non_zero_exit_code_is_an_error()
        {
            Netsh.Run(Harmless("cmd.exe", "/c exit 0"), TimeSpan.FromSeconds(15));
            var e = Assert.Throws<InvalidOperationException>(() => Netsh.Run(Harmless("cmd.exe", "/c exit 3"), TimeSpan.FromSeconds(15)));
            Assert.Contains("3", e.Message);
        }

        [Fact]
        public void Slow_command_is_stopped()
        {
            var sw = Stopwatch.StartNew();
            Assert.Throws<TimeoutException>(() => Netsh.Run(Harmless("ping.exe", "-n 30 127.0.0.1"), TimeSpan.FromMilliseconds(300)));
            Assert.InRange(sw.Elapsed.TotalSeconds, 0.2, 15);
        }

        [Fact]
        public void Auto_tuning_command() =>
            Assert.Equal("int tcp set global autotuninglevel=highlyrestricted", WindowsSettings.AutoTuningArguments("highlyrestricted"));

        [Fact]
        public void Name_servers_are_read_exactly_or_not_at_all()
        {
            string[] V4(string text) => WindowsSettings.ParseNameServers(text, AddressFamily.InterNetwork);
            Assert.Empty(V4(""));
            Assert.Empty(V4("  "));
            Assert.Equal(new[] { "192.0.2.1", "192.0.2.2", "192.0.2.3" }, V4("192.0.2.1,192.0.2.2 192.0.2.3"));
            Assert.Equal(new[] { "fe80::1%12" }, WindowsSettings.ParseNameServers("FE80::1%12", AddressFamily.InterNetworkV6));
            Assert.Throws<InvalidOperationException>(() => V4("192.0.2.1,x"));
            Assert.Throws<InvalidOperationException>(() => V4("2001:db8::1"));
        }

        static (List<string> Written, Exception? Error) Change(FixOp before, bool sticks, int failAt = 0)
        {
            var written = new List<string>();
            var error = Record.Exception(() => WindowsSettings.ChangeOrPutBack(new SetAutoTuning("normal"), before, op =>
            {
                written.Add(op.Encode());
                if (written.Count == failAt) throw new TimeoutException();
            }, _ => sticks));
            return (written, error);
        }

        [Fact]
        public void Single_value_change_is_checked_and_put_back_on_failure()
        {
            var before = new SetAutoTuning("disabled");
            var ok = Change(before, true);
            Assert.Null(ok.Error);
            Assert.Equal(new[] { "autotuning|normal" }, ok.Written);

            var notKept = Change(before, false);
            Assert.IsType<InvalidOperationException>(notKept.Error);
            Assert.Equal(new[] { "autotuning|normal", "autotuning|disabled" }, notKept.Written);

            var failed = Change(before, true, failAt: 1);
            Assert.IsType<TimeoutException>(failed.Error);
            Assert.Equal(new[] { "autotuning|normal", "autotuning|disabled" }, failed.Written);
        }

        [Fact]
        public void Nothing_is_written_when_the_current_value_could_not_be_put_back()
        {
            var (written, error) = Change(new SetUpdateSharing(99), true);
            Assert.IsType<InvalidOperationException>(error);
            Assert.Empty(written);
        }
    }
}
