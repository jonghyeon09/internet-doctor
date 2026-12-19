using System;
using System.Runtime.CompilerServices;
using System.Windows;
using InternetDoctor.Fixing;

namespace InternetDoctor
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args) =>
            args.Length > 0 && args[0] == ElevatedArguments.Switch ? ElevatedHost.Run(args) : RunWindow();

        /// <summary>권한 쪽에서 WPF를 읽어 들이지 않게 따로 둔다.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunWindow()
        {
            var app = new Application();
            var window = new Window { Title = "인터넷 진단", Width = 800, Height = 600 };
            return app.Run(window);
        }
    }
}
