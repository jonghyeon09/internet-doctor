using System;
using System.Windows;
using System.Windows.Media;

namespace InternetDoctor.Ui
{
    /// <summary>두 장비 사이의 선. 상태마다 모양이 달라 색 없이도 구별된다. 뜻은 아래 글자가 말하므로 화면 읽기 프로그램에는 보이지 않는다.</summary>
    internal sealed class SegmentLine : FrameworkElement
    {
        const double Thin = 4, Thick = 10, Stripe = 6, Gap = 5, BreakWidth = 18;

        public static readonly DependencyProperty KindProperty = Brushlike(nameof(Kind), typeof(LineKind), LineKind.Waiting);
        public static readonly DependencyProperty NormalProperty = Brushlike(nameof(Normal), typeof(Brush), null);
        public static readonly DependencyProperty SlowProperty = Brushlike(nameof(Slow), typeof(Brush), null);
        public static readonly DependencyProperty SlowLightProperty = Brushlike(nameof(SlowLight), typeof(Brush), null);
        public static readonly DependencyProperty UnknownProperty = Brushlike(nameof(Unknown), typeof(Brush), null);
        public static readonly DependencyProperty IdleProperty = Brushlike(nameof(Idle), typeof(Brush), null);

        static DependencyProperty Brushlike(string name, Type type, object? value) =>
            DependencyProperty.Register(name, type, typeof(SegmentLine), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

        public LineKind Kind { get => (LineKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public Brush Normal { get => (Brush)GetValue(NormalProperty); set => SetValue(NormalProperty, value); }
        public Brush Slow { get => (Brush)GetValue(SlowProperty); set => SetValue(SlowProperty, value); }
        public Brush SlowLight { get => (Brush)GetValue(SlowLightProperty); set => SetValue(SlowLightProperty, value); }
        public Brush Unknown { get => (Brush)GetValue(UnknownProperty); set => SetValue(UnknownProperty, value); }
        public Brush Idle { get => (Brush)GetValue(IdleProperty); set => SetValue(IdleProperty, value); }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, middle = ActualHeight / 2;
            void Bar(Brush brush, double x, double width, double height)
            {
                if (width > 0) d.DrawRectangle(brush, null, new Rect(x, middle - height / 2, width, height));
            }
            void Dashes(Brush brush, double length, double space, double height)
            {
                for (double x = 0; x < w; x += length + space) Bar(brush, x, Math.Min(length, w - x), height);
            }

            switch (Kind)
            {
                case LineKind.Normal:
                    Bar(Normal, 0, w, Thin);
                    break;
                case LineKind.Slow:
                    Bar(SlowLight, 0, w, Thick);
                    Dashes(Slow, Stripe, Gap, Thick);
                    break;
                case LineKind.Broken:
                    double half = Math.Max(0, (w - BreakWidth) / 2);
                    Bar(Slow, 0, half, Thin);
                    Bar(Slow, w - half, half, Thin);
                    Bar(Slow, half - 2, 2, Thick + 6); // 잘린 끝
                    Bar(Slow, w - half, 2, Thick + 6);
                    break;
                case LineKind.Unknown:
                    Dashes(Unknown, 3, 4, 3);
                    break;
                case LineKind.Measuring:
                    Dashes(Normal, 10, 5, Thin);
                    break;
                case LineKind.Measured:
                    Bar(Normal, 0, w, 2);
                    break;
                default:
                    Bar(Idle, 0, w, 2);
                    break;
            }
        }
    }
}
