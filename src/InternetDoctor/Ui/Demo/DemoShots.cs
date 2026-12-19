#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Ui.Demo
{
    /// <summary>가짜 PC로 모든 상태를 만들고 우리 창의 내용만 그려 저장한다. 바탕 화면은 찍지 않는다.</summary>
    internal static class DemoShots
    {
        static readonly Palette.SystemTheme Night = new Palette.SystemTheme(Colors.Black, Colors.White,
            Color.FromRgb(0x8e, 0xe3, 0xf0), Colors.Black, Color.FromRgb(0x75, 0xe9, 0xfc), Color.FromRgb(0xa6, 0xa6, 0xa6));
        static readonly string[] InContrast = { "04", "07", "10", "16", "20" };

        sealed class State
        {
            public string Name = "", Pc = "";
            /// <summary>이 상태까지 가는 길.</summary>
            public Func<MainViewModel, Task> Go = _ => Task.CompletedTask;
            public Action<DemoPc> Setup = _ => { };
            /// <summary>가짜 PC로 만들기 어려운 끝은 정해 둔 결과로 바꿔 준다.</summary>
            public Func<IDoctor, IDoctor> Doctor = d => d;
            public bool ScrollToEnd;
        }

        static async Task Do(MainViewModel m, Command c)
        {
            if (!c.CanExecute()) throw new InvalidOperationException("command is off");
            c.Execute();
            await m.Running;
        }

        static Task Scan(MainViewModel m) => Do(m, m.Scan);
        static async Task Fix(MainViewModel m) { await Scan(m); await Do(m, m.Fix); }
        static async Task FindApp(MainViewModel m) { await Scan(m); await Do(m, m.FindApp); }
        static async Task Details(MainViewModel m) { await Scan(m); m.ShowDetails.Execute(); }
        /// <summary>멈춰 둔 곳까지만 간다.</summary>
        static Task Begin(Command c) { c.Execute(); return Task.Delay(250); }
        static async Task BeginFix(MainViewModel m) { await Scan(m); await Begin(m.Fix); }

        static Task Undo(MainViewModel m) => Do(m, m.Undo);
        static FixRun Offline(Outcome outcome) => ScriptedDoctor.Run(true, (ProblemId.Dns, outcome));

        static readonly State[] States =
        {
            new State { Name = "01-start", Pc = "healthy" },
            new State { Name = "02-start-undo", Pc = "undo" },
            new State { Name = "03-start-damaged", Pc = "damaged" },
            new State { Name = "04-scanning", Pc = "healthy", Go = m => Begin(m.Scan), Setup = p => p.HoldAt = "Dns" },
            new State { Name = "05-metered", Pc = "metered", Go = m => Begin(m.Scan) },
            new State { Name = "06-healthy", Pc = "healthy", Go = Scan },
            new State { Name = "07-wifi", Pc = "wifi", Go = Scan },
            new State { Name = "08-dns-desktop", Pc = "dns", Go = Scan },
            new State { Name = "09-dns-laptop", Pc = "laptop", Go = Scan },
            new State { Name = "10-offline", Pc = "offline", Go = Scan },
            new State { Name = "11-proxy", Pc = "proxy", Go = Scan },
            new State { Name = "12-unknown", Pc = "unknown", Go = Scan },
            new State { Name = "13-vpn", Pc = "vpn", Go = Scan },
            new State { Name = "14-app", Pc = "app", Go = Scan },
            new State { Name = "15-app-finding", Pc = "app", Go = async m => { await Scan(m); await Begin(m.FindApp); }, Setup = p => p.HoldAt = "Elevated" },
            new State { Name = "16-app-found", Pc = "app", Go = FindApp },
            new State { Name = "17-app-unknown", Pc = "app", Go = FindApp, Setup = p => p.Apps = new AppUsage[0] },
            new State { Name = "18-fixing", Pc = "dns", Go = BeginFix, Setup = p => p.HoldAt = "Elevated" },
            new State { Name = "19-close-blocked", Pc = "dns", Go = async m => { await BeginFix(m); m.TryClose(); }, Setup = p => p.HoldAt = "Elevated" },
            new State { Name = "20-after-fix", Pc = "afterfix", Go = Fix },
            new State { Name = "21-declined", Pc = "dns", Go = Fix, Setup = p => p.Declines = true },
            new State { Name = "22-after-undo", Pc = "undo", Go = m => Do(m, m.Undo) },
            new State { Name = "23-details", Pc = "wifi", Go = Details },
            new State { Name = "24-details-fix", Pc = "afterfix", Go = async m => { await Fix(m); m.ShowDetails.Execute(); } },
            new State { Name = "25-details-wifi", Pc = "denied", Go = Details },
            new State { Name = "26-copied", Pc = "healthy", Go = async m => { await Details(m); m.CopyResult.Execute(); } },
            new State { Name = "27-isp", Pc = "isp", Go = Scan },
            new State { Name = "28-wifi-end", Pc = "wifi", Go = Scan, ScrollToEnd = true },
            new State { Name = "29-undo-end", Pc = "undo", Go = Scan, ScrollToEnd = true },
            new State { Name = "30-after-fix-end", Pc = "afterfix", Go = Fix, ScrollToEnd = true },
            new State { Name = "31-remeasuring", Pc = "dns", Go = async m => { await BeginFix(m); m.TryClose(); }, Doctor = ScriptedDoctor.Remeasuring },
            new State { Name = "32-app-stopping", Pc = "app", Go = async m => { await Scan(m); await Begin(m.FindApp); m.Cancel.Execute(); }, Setup = p => p.IgnoresCancel = true },
            new State { Name = "33-dns-silent", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(ScriptedDoctor.Run(false, (ProblemId.Dns, Outcome.NoChange)), ProblemId.Dns) },
            new State { Name = "34-off-fix-undo", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(Offline(Outcome.ChangedUnmeasured), ProblemId.Dns) },
            new State { Name = "35-off-fix-back", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(Offline(Outcome.RolledBack)) },
            new State { Name = "36-off-fix-lock", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(Offline(Outcome.ChangedUnmeasured), null) },
            new State { Name = "37-off-already", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(Offline(Outcome.ChangedUnmeasured) with { WasOnline = false }, ProblemId.Dns) },
            new State { Name = "38-off-undone", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(Offline(Outcome.ChangedUnmeasured)) },
            new State { Name = "39-off-undo-left", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(Offline(Outcome.ChangedUnmeasured), ProblemId.UpdateSharing) },
            new State { Name = "41-off-undo-skip", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(Offline(Outcome.ChangedUnmeasured) with { Skipped = new[] { (ProblemId.UpdateSharing, UndoCheck.ChangedElsewhere) } }) },
            new State { Name = "42-off-undo-lock", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(Offline(Outcome.ChangedUnmeasured), null) },
            new State { Name = "43-dns-mixed", Pc = "dns", Go = Fix, Doctor = ScriptedDoctor.ForFix(ScriptedDoctor.Run(false, (ProblemId.Dns, Outcome.NoChange), (ProblemId.AutoTuning, Outcome.Improved)), ProblemId.Dns, ProblemId.AutoTuning) },
            new State { Name = "44-undo-unsure", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(ScriptedDoctor.Run(false, (ProblemId.Dns, Outcome.Failed))) },
            new State { Name = "45-undo-lock", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(ScriptedDoctor.Run(false, (ProblemId.Dns, Outcome.Failed)), null) },
            new State { Name = "46-undo-retry", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(ScriptedDoctor.Run(false, (ProblemId.Dns, Outcome.Failed)), ProblemId.Dns) },
            new State { Name = "47-undo-silent", Pc = "dns", Go = Undo, Doctor = ScriptedDoctor.ForUndo(Offline(Outcome.ChangedUnmeasured) with { IsOriginalDnsSilent = true }) },
            new State { Name = "48-start-wifi", Pc = "wifi" },
            new State { Name = "49-start-gone", Pc = "unplugged" },
            new State { Name = "50-dead-dns", Pc = "dead-dns", Go = Scan },
            new State { Name = "51-dns-spare", Pc = "dead-dns-spare", Go = Scan },
            new State { Name = "52-proxy-spare", Pc = "proxy-spare", Go = Scan },
            new State { Name = "53-dns-profile", Pc = "dead-dns-spare", Go = Scan, Setup = p => p.SetDnsPerProfile() },
            new State { Name = "54-details-dead", Pc = "dead-dns", Go = Details, ScrollToEnd = true },
        };

        /// <param name="only">이 글자로 시작하는 상태만. 비어 있으면 모두.</param>
        public static int Run(string folder, string only)
        {
            Directory.CreateDirectory(folder);
            var app = Desktop.CreateApplication();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += async (_, __) =>
            {
                int code = 0;
                try
                {
                    foreach (var s in States.Where(s => s.Name.StartsWith(only, StringComparison.Ordinal)))
                    {
                        await SaveAsync(s, folder, "100", 520, 680, 1);
                        await SaveAsync(s, folder, "150", 520, 680, 1.5);
                        await SaveAsync(s, folder, "min", 460, 560, 1);
                    }
                    Desktop.SetPalette(app, Palette.HighContrast(Night));
                    foreach (var s in States.Where(s => s.Name.StartsWith(only, StringComparison.Ordinal) && InContrast.Contains(s.Name.Substring(0, 2)))) await SaveAsync(s, folder, "hc", 520, 680, 1);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine(e);
                    File.WriteAllText(Path.Combine(folder, "error.txt"), e.ToString());
                    code = 1;
                }
                app.Shutdown(code);
            };
            return app.Run();
        }

        static async Task SaveAsync(State state, string folder, string variant, double width, double height, double scale)
        {
            using (var pc = DemoPc.Find(state.Pc)!)
            {
                pc.StepMs = 1;
                state.Setup(pc);
                var model = DemoPc.CreateModel(state.Doctor(pc.CreateDoctor()));
                await model.StartAsync();
                var window = new MainWindow(model, () => { })
                {
                    Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false,
                };
                window.Show();
                await state.Go(model);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (state.ScrollToEnd) Find<ScrollViewer>(window)!.ScrollToEnd();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                var root = (FrameworkElement)window.Content;
                var image = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                image.Render(root);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using (var file = File.Create(Path.Combine(folder, $"{state.Name}@{variant}.png"))) png.Save(file);
                window.Hide(); // 멈춰 둔 고치기가 있는 창은 닫히지 않는다. 프로그램이 끝날 때 함께 사라진다
            }
        }

        static T? Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) return found;
                if (Find<T>(child) is T deeper) return deeper;
            }
            return null;
        }
    }
}
#endif
