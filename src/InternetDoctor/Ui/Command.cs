using System;
using System.Windows.Input;

namespace InternetDoctor.Ui
{
    /// <summary>할 수 없을 때는 눌러도 아무 일도 하지 않는다(단추가 꺼지기 전의 두 번째 클릭 포함).</summary>
    internal sealed class Command : ICommand
    {
        readonly Action _run;
        readonly Func<bool> _can;

        public Command(Action run, Func<bool> can) { _run = run; _can = can; }

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter = null) => _can();
        public void Execute(object? parameter = null) { if (_can()) _run(); }
        public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
