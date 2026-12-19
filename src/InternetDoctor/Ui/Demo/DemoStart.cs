#if DEBUG
using System.IO;
using System.Linq;
using System.Windows;

namespace InternetDoctor.Ui.Demo
{
    /// <summary>
    /// 개발용 실행(DEBUG 빌드에만 있다).
    /// --demo 이름 : 가짜 PC로 화면을 띄운다. 설정, 권한 쪽, 되돌리기 파일이 모두 가짜라 이 PC는 바뀌지 않는다.
    /// --demo-shots 폴더 : 모든 상태를 화면 밖의 창에 그려 PNG로 저장하고 끝낸다.
    /// --offscreen : 진짜 프로그램을 화면 밖에 초점 없이 띄운다.
    /// </summary>
    internal static class DemoStart
    {
        const int UnknownName = 2;

        public static bool TryRun(string[] args, out int code)
        {
            code = 0;
            switch (args.FirstOrDefault())
            {
                case "--demo": code = args.Length < 2 ? UnknownName : Show(args[1], args.Contains("--offscreen")); return true;
                case "--demo-shots" when args.Length == 2: code = DemoShots.Run(Path.GetFullPath(args[1])); return true;
                case "--offscreen" when args.Length == 1: code = Desktop.Run(MoveAway); return true;
                default: return false;
            }
        }

        static int Show(string name, bool isOffScreen)
        {
            using (var pc = DemoPc.Find(name))
            {
                if (pc == null) return UnknownName;
                var app = Desktop.CreateApplication();
                var window = new MainWindow(pc.CreateModel(), () => { });
                window.Title += " (demo)";
                if (isOffScreen) MoveAway(window);
                return app.Run(window);
            }
        }

        public static void MoveAway(Window window)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = 0;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
        }
    }
}
#endif
