using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace InternetDoctor.Ui
{
    /// <summary>글자가 바뀌거나 나타나면 화면 읽기 프로그램에 알리는 글.</summary>
    internal sealed class LiveText : TextBlock
    {
        static LiveText() => TextProperty.OverrideMetadata(typeof(LiveText), new FrameworkPropertyMetadata((o, _) => ((LiveText)o).Announce()));

        public LiveText()
        {
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
            IsVisibleChanged += (_, __) => Announce();
        }

        void Announce()
        {
            if (!IsVisible || string.IsNullOrEmpty(Text) || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// <summary>보이게 될 때 초점을 받는다. 화면이 바뀌면 누른 단추가 사라지므로, 제목으로 옮겨야 읽어 주고 Tab이 그다음부터 이어진다.</summary>
    internal static class Focusing
    {
        public static readonly DependencyProperty OnShowProperty =
            DependencyProperty.RegisterAttached("OnShow", typeof(bool), typeof(Focusing), new PropertyMetadata(false, OnChanged));

        public static bool GetOnShow(DependencyObject o) => (bool)o.GetValue(OnShowProperty);
        public static void SetOnShow(DependencyObject o, bool value) => o.SetValue(OnShowProperty, value);

        static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            if (!(o is FrameworkElement element) || !(bool)e.NewValue) return;
            element.IsVisibleChanged += (_, change) =>
            {
                // 화면이 처음 나올 때는 제목이 마지막에 받는다
                var priority = element is TextBlock ? DispatcherPriority.ContextIdle : DispatcherPriority.Loaded;
                if ((bool)change.NewValue) element.Dispatcher.BeginInvoke(priority, new Action(() => Take(element)));
            };
        }

        /// <summary>다른 프로그램을 쓰고 있으면 우리 창으로 돌아온 뒤에 옮긴다. SetFocusedElement는 창까지 앞으로 내보내므로 쓰지 않는다.</summary>
        static void Take(FrameworkElement element)
        {
            if (!element.IsVisible || !(Window.GetWindow(element) is Window window)) return;
            if (window.IsActive) { Keyboard.Focus(element); return; }
            EventHandler? activated = null;
            activated = (_, __) =>
            {
                window.Activated -= activated;
                // 윈도우가 예전 초점을 되살린 다음에 옮긴다
                element.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (element.IsVisible && window.IsActive) Keyboard.Focus(element); }));
            };
            window.Activated += activated;
        }
    }
}
