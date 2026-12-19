using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InternetDoctor.Ui;

namespace InternetDoctor.Tests.Ui
{
    /// <summary>창을 시험하는 화면 스레드 하나. 창은 보이지 않는 별도 데스크톱에 띄워, 쓰는 사람의 화면과 초점을 건드릴 수 없다.</summary>
    internal static class WpfThread
    {
        static readonly Lazy<Dispatcher> Ui = new Lazy<Dispatcher>(() =>
        {
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() =>
            {
                try
                {
                    LeaveUserDesktop();
                    Desktop.CreateApplication().ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }
                catch (Exception e) { ready.SetException(e); return; }
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return ready.Task.Result;
        });

        public static Task Run(Func<Task> test) => Ui.Value.InvokeAsync(test).Task.Unwrap();

        public static MainWindow Show(MainViewModel model, Action? closing = null)
        {
            var window = new MainWindow(model, closing ?? (() => { }))
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false,
            };
            window.Show();
            return window;
        }

        /// <summary>배치와 초점 옮기기까지 끝나기를 기다린다.</summary>
        public static async Task Settle()
        {
            for (int i = 0; i < 2; i++) await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>시험용 데스크톱 안에서만 초점을 준다.</summary>
        public static void TakeKeys(Window window) => SetFocus(new WindowInteropHelper(window).Handle);

        /// <summary>창이 스스로 앞으로 나섰으면 true.</summary>
        public static bool IsActive(Window window) => GetActiveWindow() == new WindowInteropHelper(window).Handle;

        /// <summary>보이지 않는 별도 데스크톱으로 옮긴다. 실패하면 창을 하나도 띄우지 않고 멈춘다.</summary>
        static void LeaveUserDesktop()
        {
            const uint AllDesktopRights = 0x01FF;
            IntPtr desktop = CreateDesktop("InternetDoctor-tests-" + Guid.NewGuid().ToString("N"), null, IntPtr.Zero, 0, AllDesktopRights, IntPtr.Zero);
            if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop)) throw new Win32Exception();
        }

        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateDesktop(string name, string? device, IntPtr mode, int flags, uint access, IntPtr security);

        /// <summary>진짜 자판 대신 이 창에만 누름을 보낸다.</summary>
        public static void Press(Window window, Key key)
        {
            foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key) { RoutedEvent = routed });
        }

        public static IEnumerable<T> Visible<T>(DependencyObject parent) where T : UIElement =>
            Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i))
                .SelectMany(c => (c is T t && t.IsVisible ? new[] { t } : new T[0]).Concat(Visible<T>(c)));
    }
}
