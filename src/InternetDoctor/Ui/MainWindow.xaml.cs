using System;
using System.ComponentModel;
using System.Windows;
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
