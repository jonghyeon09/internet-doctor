using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace InternetDoctor.Ui
{
    /// <summary>창 하나. 화면은 Screen에 따라 바뀌고, 닫을 때 하던 일을 안전하게 끝낸다.</summary>
    internal partial class MainWindow : Window
    {
        readonly MainViewModel _model;
        readonly Action _closing;
        bool _isClosing, _isFinished;

        /// <summary>closing은 닫기로 정해져 창이 사라질 때 한 번 부른다.</summary>
        public MainWindow(MainViewModel model, Action closing)
        {
            InitializeComponent();
            _model = model;
            _closing = closing;
            DataContext = model;
            // 배율이 큰 노트북에서는 화면이 창보다 낮을 수 있다
            MinHeight = Math.Min(MinHeight, SystemParameters.WorkArea.Height);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        }

        /// <summary>글이 길면 초점이 아래 단추에 있어도 자판으로 넘겨 볼 수 있다.</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || !(FindBody(this) is ScrollViewer body)) return;
            switch (e.Key)
            {
                case Key.PageDown: body.PageDown(); break;
                case Key.PageUp: body.PageUp(); break;
                case Key.Home: body.ScrollToTop(); break;
                case Key.End: body.ScrollToBottom(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>화면마다 하나씩 있는 본문.</summary>
        static ScrollViewer? FindBody(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if ((child as ScrollViewer ?? FindBody(child)) is ScrollViewer found) return found;
            }
            return null;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_isFinished) return;
            e.Cancel = true;
            if (_isClosing || !_model.TryClose()) return;
            _isClosing = true;
            Dispatcher.BeginInvoke(new Action(FinishAsync)); // 닫는 중에는 숨기거나 다시 닫을 수 없다
        }

        /// <summary>창은 바로 숨기고, 취소한 측정이 끝난 뒤에 프로그램을 끝낸다. 남은 네이티브 호출이 있는 채로 끝내면 비정상 종료가 된다.</summary>
        async void FinishAsync()
        {
            try
            {
                Hide();
                _closing();
                await _model.ShutdownAsync();
            }
            catch (Exception) { } // 끝내는 중이라 알릴 화면이 없다. 닫기는 계속한다
            _isFinished = true;
            Close();
        }

        /// <summary>두 번째로 실행했을 때 이 창을 보인다.</summary>
        public void BringToFront()
        {
            if (_isClosing) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }
    }
}
