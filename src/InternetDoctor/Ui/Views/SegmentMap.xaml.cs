using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace InternetDoctor.Ui.Views
{
    /// <summary>내 PC부터 사이트까지 네 칸과 그 사이의 선. Items가 없으면 선만 그린다(시작 화면).</summary>
    internal partial class SegmentMap : UserControl
    {
        public static readonly DependencyProperty ItemsProperty =
            DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<SegmentItem>), typeof(SegmentMap));

        public SegmentMap() { InitializeComponent(); }

        public IReadOnlyList<SegmentItem>? Items { get => (IReadOnlyList<SegmentItem>?)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    }
}
