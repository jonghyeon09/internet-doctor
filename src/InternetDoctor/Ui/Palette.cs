using System.Windows;
using System.Windows.Media;

namespace InternetDoctor.Ui
{
    /// <summary>화면의 색. 고대비에서는 사용자가 고른 윈도우 색만 쓰고, 구별은 글자와 선 모양이 맡는다.</summary>
    internal static class Palette
    {
        /// <summary>윈도우 고대비 색. 시험에서는 다른 색을 넣는다.</summary>
        internal sealed record SystemTheme(Color Page, Color Ink, Color Fill, Color FillText, Color Link, Color Disabled)
        {
            public static SystemTheme Current => new SystemTheme(SystemColors.WindowColor, SystemColors.WindowTextColor,
                SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.HotTrackColor, SystemColors.GrayTextColor);
        }

        public static ResourceDictionary Light() => Build(
            page: Hex("#ffffff"), ink: Hex("#17252b"), soft: Hex("#54666e"), line: Hex("#d9e1e4"), pane: Hex("#f3f6f7"), node: Hex("#8ea0a7"),
            go: Hex("#0b6b63"), goHover: Hex("#08564f"), goText: Hex("#ffffff"), link: Hex("#0b6b63"), normalLine: Hex("#0b6b63"),
            slow: Hex("#b3420f"), slowLight: Hex("#f0b08f"), slowPane: Hex("#fcece3"), slowEdge: Hex("#fcece3"), unknown: Hex("#6b7c84"),
            off: Hex("#e6ecee"), offText: Hex("#5f7078"));

        public static ResourceDictionary HighContrast(SystemTheme t) => Build(
            page: t.Page, ink: t.Ink, soft: t.Ink, line: t.Ink, pane: t.Page, node: t.Ink,
            go: t.Fill, goHover: t.Fill, goText: t.FillText, link: t.Link, normalLine: t.Ink,
            slow: t.Ink, slowLight: t.Page, slowPane: t.Page, slowEdge: t.Ink, unknown: t.Ink,
            off: t.Page, offText: t.Disabled);

        static Color Hex(string text) => (Color)ColorConverter.ConvertFromString(text);

        static ResourceDictionary Build(Color page, Color ink, Color soft, Color line, Color pane, Color node, Color go, Color goHover, Color goText,
            Color link, Color normalLine, Color slow, Color slowLight, Color slowPane, Color slowEdge, Color unknown, Color off, Color offText)
        {
            var colors = new ResourceDictionary();
            void Add(string key, Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                colors.Add(key, brush);
            }
            Add("Page", page); Add("Ink", ink); Add("Soft", soft); Add("Line", line); Add("Pane", pane); Add("Node", node);
            Add("Go", go); Add("GoHover", goHover); Add("GoText", goText); Add("Link", link); Add("NormalLine", normalLine);
            Add("Slow", slow); Add("SlowLight", slowLight); Add("SlowPane", slowPane); Add("SlowEdge", slowEdge); Add("Unknown", unknown);
            Add("Off", off); Add("OffText", offText);
            return colors;
        }
    }
}
