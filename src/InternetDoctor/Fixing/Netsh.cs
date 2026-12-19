using System;
using System.Diagnostics;
using System.IO;

namespace InternetDoctor.Fixing
{
    internal static class Netsh
    {
        const int KillWaitMs = 5000;
        static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

        public static void Run(string arguments) => Run(StartInfo(arguments), Limit);

        /// <summary>관리자 권한으로 도는 프로그램이므로 PATH에서 찾지 않고 System32의 전체 경로를 쓴다.</summary>
        internal static ProcessStartInfo StartInfo(string arguments) =>
            new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory,
            };

        /// <summary>종료 코드가 0이 아니면 예외, 시간이 지나면 끝내고 예외.</summary>
        internal static void Run(ProcessStartInfo info, TimeSpan limit)
        {
            using (var process = Process.Start(info) ?? throw new InvalidOperationException("command did not start"))
            {
                if (!process.WaitForExit((int)limit.TotalMilliseconds))
                {
                    try
                    {
                        process.Kill();
                        process.WaitForExit(KillWaitMs); // 되돌리는 명령과 겹치지 않게 끝난 것을 확인한다
                    }
                    catch (Exception) { } // 그사이 스스로 끝났을 수 있다
                    throw new TimeoutException("command timed out");
                }
                if (process.ExitCode != 0) throw new InvalidOperationException($"command failed with exit code {process.ExitCode}");
            }
        }
    }
}
