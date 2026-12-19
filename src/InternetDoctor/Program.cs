using System;
using System.Runtime.CompilerServices;
using InternetDoctor.Fixing;

namespace InternetDoctor
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args) =>
            args.Length > 0 && args[0] == ElevatedArguments.Switch ? ElevatedHost.Run(args) : RunWindow(args);

        /// <summary>권한 쪽에서 WPF를 읽어 들이지 않게 따로 둔다.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunWindow(string[] args)
        {
#if DEBUG
            if (Ui.Demo.DemoStart.TryRun(args, out int code)) return code;
#endif
            return Ui.Desktop.Run();
        }
    }
}
