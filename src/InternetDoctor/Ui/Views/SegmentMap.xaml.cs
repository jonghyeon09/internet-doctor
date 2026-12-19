using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace InternetDoctor.Ui.Views
{
    /// <summary>내 PC부터 사이트까지 위에서 아래로 잇는 네 장비와 그 사이의 선. 설명은 해당하는 자리 옆에 붙는다. Items가 없으면 선만 그린다(시작 화면).</summary>
    internal partial class SegmentMap : UserControl
    {
        public static readonly DependencyProperty ItemsProperty =
            DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<SegmentItem>), typeof(SegmentMap));
        public static readonly DependencyProperty PcContentProperty = DependencyProperty.Register(nameof(PcContent), typeof(object), typeof(SegmentMap));
        public static readonly DependencyProperty SiteContentProperty = DependencyProperty.Register(nameof(SiteContent), typeof(object), typeof(SegmentMap));

        public SegmentMap() { InitializeComponent(); }

        public IReadOnlyList<SegmentItem>? Items { get => (IReadOnlyList<SegmentItem>?)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
        /// <summary>"내 PC" 아래에 보일 것.</summary>
        public object? PcContent { get => GetValue(PcContentProperty); set => SetValue(PcContentProperty, value); }
        /// <summary>"사이트" 아래에 보일 것.</summary>
        public object? SiteContent { get => GetValue(SiteContentProperty); set => SetValue(SiteContentProperty, value); }
    }
}
