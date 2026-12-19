using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace InternetDoctor.Ui
{
    /// <summary>보이는 높이에서 화면의 위아래 여백(22 + 24)을 뺀다. 1을 더 빼서, 반올림 때문에 필요 없는 스크롤 막대가 생기지 않게 한다.</summary>
    internal sealed class InsidePage : IValueConverter
    {
        public static readonly InsidePage Height = new InsidePage();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Math.Max(0, Math.Floor((double)value) - 47);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>화면이 처음 나올 때 잠깐 길었던 내용이 줄어도 스크롤 막대가 남는 일이 있다. 다 보이는데 막대가 있으면 다시 재게 한다.</summary>
    internal static class StaleScrollBar
    {
        public static readonly DependencyProperty IsClearedProperty =
            DependencyProperty.RegisterAttached("IsCleared", typeof(bool), typeof(StaleScrollBar), new PropertyMetadata(false, OnChanged));

        public static bool GetIsCleared(DependencyObject o) => (bool)o.GetValue(IsClearedProperty);
        public static void SetIsCleared(DependencyObject o, bool value) => o.SetValue(IsClearedProperty, value);

        static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            if (o is ScrollViewer body && (bool)e.NewValue) body.ScrollChanged += (_, __) =>
            {
                if (body.ScrollableHeight == 0 && body.ComputedVerticalScrollBarVisibility == Visibility.Visible) body.InvalidateMeasure();
            };
        }
    }
}
