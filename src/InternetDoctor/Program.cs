using System;
using System.Windows;

namespace InternetDoctor
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var app = new Application();
            var window = new Window { Title = "인터넷 진단", Width = 800, Height = 600 };
            return app.Run(window);
        }
    }
}
