using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace InternetDoctor.Ui
{
    internal abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        /// <summary>빈 이름이면 모든 속성이 바뀐 것으로 알린다.</summary>
        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
