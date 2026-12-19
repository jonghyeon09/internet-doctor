using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace InternetDoctor.Ui
{
    /// <summary>두 장비를 위아래로 잇는 선. 상태마다 모양이 달라 색 없이도 구별된다. 뜻은 옆의 글자가 말하므로 화면 읽기 프로그램에는 보이지 않는다.</summary>
    internal sealed class SegmentLine : FrameworkElement
    {
        const double Faint = 3, Thin = 6, Thick = 14, Stripe = 6, Gap = 5, BreakLength = 20;

        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(LineKind), typeof(SegmentLine),
            new FrameworkPropertyMetadata(LineKind.Waiting, FrameworkPropertyMetadataOptions.AffectsRender, (o, e) => ((SegmentLine)o).OnKindChanged((LineKind)e.NewValue)));
        /// <summary>다 잰 선이 위에서부터 차오른 만큼(0~1).</summary>
        static readonly DependencyProperty FilledProperty = Brushlike("Filled", typeof(double), 1.0);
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

        /// <summary>한 구간을 다 쟀을 때만 움직인다. 윈도우에서 애니메이션을 껐으면 바로 채운다.</summary>
        void OnKindChanged(LineKind kind)
        {
            bool moves = kind == LineKind.Measured && IsLoaded && SystemParameters.ClientAreaAnimation;
            BeginAnimation(FilledProperty, moves ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop } : null);
        }

        protected override void OnRender(DrawingContext d)
        {
            double h = ActualHeight, center = ActualWidth / 2;
            void Bar(Brush brush, double y, double height, double width)
            {
                if (height > 0) d.DrawRectangle(brush, null, new Rect(center - width / 2, y, width, height));
            }
            void Dashes(Brush brush, double length, double space, double width)
            {
                for (double y = 0; y < h; y += length + space) Bar(brush, y, Math.Min(length, h - y), width);
            }

            switch (Kind)
            {
                case LineKind.Normal:
                    Bar(Normal, 0, h, Thin);
                    break;
                case LineKind.Slow:
                    Bar(SlowLight, 0, h, Thick);
                    Dashes(Slow, Stripe, Gap, Thick);
                    break;
                case LineKind.Broken:
                    double half = Math.Max(0, (h - BreakLength) / 2);
                    Bar(Slow, 0, half, Thin);
                    Bar(Slow, h - half, half, Thin);
                    Bar(Slow, half - 3, 3, Thick + 6); // 잘린 끝
                    Bar(Slow, h - half, 3, Thick + 6);
                    break;
                case LineKind.Unknown:
                    Dashes(Unknown, 4, 5, 4);
                    break;
                case LineKind.Measuring:
                    Dashes(Normal, 10, 6, Thin);
                    break;
                case LineKind.Measured:
                    Bar(Idle, 0, h, Faint);
                    Bar(Normal, 0, h * (double)GetValue(FilledProperty), Faint);
                    break;
                default:
                    Bar(Idle, 0, h, Faint);
                    break;
            }
        }
    }
}
