using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace InternetDoctor.Ui
{
    /// <summary>한국어 글이 낱말 가운데에서 줄이 바뀌지 않게 한다(WPF에는 keep-all이 없다). 화면 읽기 프로그램에는 원래 글을 준다.</summary>
    internal static class Words
    {
        const char Joiner = '\u2060'; // 폭이 없고 줄바꿈만 막는 글자

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Words), new PropertyMetadata(null, OnChanged));

        public static string? GetText(DependencyObject o) => (string?)o.GetValue(TextProperty);
        public static void SetText(DependencyObject o, string? value) => o.SetValue(TextProperty, value);

        static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            string text = (string?)e.NewValue ?? "";
            AutomationProperties.SetName(o, text); // 바뀌었다고 알리기 전에 이름부터 맞춘다
            ((TextBlock)o).Text = Join(text);
        }

        internal static string Join(string text)
        {
            var joined = new StringBuilder(text.Length * 2);
            for (int i = 0; i < text.Length; i++)
            {
                if (i > 0 && !char.IsWhiteSpace(text[i - 1]) && !char.IsWhiteSpace(text[i]) && (IsHangul(text[i - 1]) || IsHangul(text[i]))) joined.Append(Joiner);
                joined.Append(text[i]);
            }
            return joined.ToString();
        }

        static bool IsHangul(char c) => c >= '가' && c <= '힣';
    }
}
