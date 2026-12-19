using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Microsoft.Win32;

namespace InternetDoctor.Ui
{
    /// <summary>보통 실행. 진짜 측정과 설정을 화면에 잇고 창을 띄운다.</summary>
    internal static class Desktop
    {
        const string InstanceName = @"Local\InternetDoctor-window";
        const int Failed = 1;

        /// <param name="prepare">창을 보이기 전에 부른다(개발용 실행).</param>
        public static int Run(Action<Window>? prepare = null)
        {
            SingleInstance? instance;
            try { instance = SingleInstance.TryStart(InstanceName); }
            catch (Exception)
            {
                // 다른 권한으로 열린 창이라 부르지 못한다
                MessageBox.Show(Copy.AlreadyOpen, Copy.AppTitle);
                return 0;
            }
            if (instance == null) return 0;

            using (instance)
            {
                try
                {
                    var app = CreateApplication();
                    var owner = IntPtr.Zero;
                    var doctor = new Doctor(new WindowsProbes(), new WindowsSettings(), new ElevatedClient(() => owner), new UndoStore(UndoFolder), WebCheck.WorksAsync);
                    var model = new MainViewModel(doctor, PlainReport, CopyText, OpenLink);
                    model.Start();
                    // 닫기로 한 뒤에는 설정을 바꿀 수 없으므로 새로 실행해도 된다
                    var window = new MainWindow(model, instance.Dispose);
                    owner = new WindowInteropHelper(window).EnsureHandle();
                    ShowErrors(app, model);
                    app.SessionEnding += (_, e) => e.Cancel = !model.CanClose;
                    instance.Listen(() => window.Dispatcher.BeginInvoke(new Action(window.BringToFront)));
                    prepare?.Invoke(window);
                    return app.Run(window);
                }
                catch (Exception)
                {
                    MessageBox.Show(Copy.CannotStart, Copy.AppTitle);
                    return Failed;
                }
            }
        }

        static string UndoFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetDoctor");

        /// <summary>모양과 색은 화면들이 만들어지기 전에 있어야 하므로 프로그램에 둔다.</summary>
        internal static Application CreateApplication()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(CurrentPalette());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/InternetDoctor;component/Ui/Theme.xaml", UriKind.Relative) });
            UserPreferenceChangedEventHandler changed = (_, __) =>
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => SetPalette(app, CurrentPalette())));
            SystemEvents.UserPreferenceChanged += changed;
            app.Exit += (_, __) => SystemEvents.UserPreferenceChanged -= changed;
            return app;
        }

        internal static void SetPalette(Application app, ResourceDictionary palette) => app.Resources.MergedDictionaries[0] = palette;

        static ResourceDictionary CurrentPalette() =>
            SystemParameters.HighContrast ? Palette.HighContrast(Palette.SystemTheme.Current) : Palette.Light();

        /// <summary>명령 밖(그리기 등)에서 난 오류도 조용히 끝내지 않고 알린 뒤 계속한다.</summary>
        static void ShowErrors(Application app, MainViewModel model) => app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            model.ShowUnexpected();
        };

        /// <summary>복사할 글의 자리만 잡아 둔 것.</summary>
        internal static string PlainReport(Report r) => $"{Copy.AppTitle} {r.TakenAt:yyyy-MM-dd HH:mm}\r\n{Copy.Headline(r)}";

        static void CopyText(string text) => Clipboard.SetDataObject(text, true);

        static void OpenLink(string address)
        {
            using (Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })) { }
        }
    }
}
