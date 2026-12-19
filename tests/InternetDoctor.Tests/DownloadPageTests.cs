using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace InternetDoctor.Tests
{
    /// <summary>친구가 여는 다운로드 페이지. 잘못된 파일로 이끌거나 위험을 숨기지 않아야 한다.</summary>
    public class DownloadPageTests
    {
        static string Page => File.ReadAllText(Path.Combine(Path.GetDirectoryName(ThisFile())!, @"..\..\site\index.html"));

        // 테스트는 임시 폴더에서 실행되므로 소스 위치에서 찾는다.
        static string ThisFile([CallerFilePath] string path = "") => path;

        [Fact]
        public void Button_downloads_the_latest_release() =>
            Assert.Contains("href=\"https://github.com/jonghyeon09/internet-doctor/releases/latest/download/InternetDoctor.exe\"", Page);

        [Fact]
        public void Page_loads_nothing_from_outside()
        {
            Assert.DoesNotMatch(@"(?i)<(script|iframe|img|link)\b", Page);
            Assert.DoesNotMatch(@"(?i)@import|url\(", Page);
        }

        [Fact]
        public void Page_asks_not_to_be_indexed() =>
            Assert.Contains("<meta name=\"robots\" content=\"noindex\">", Page);

        [Fact]
        public void Page_fits_a_phone_and_sends_people_to_a_windows_pc()
        {
            Assert.Contains("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">", Page);
            Assert.Contains("윈도우 PC에서 이 페이지를 열어 받으세요", Page);
        }

        [Fact]
        public void Page_is_honest_about_risk()
        {
            Assert.Contains("아직 시험 중이에요", Page);
            Assert.Contains("실행하지 않아도 괜찮아요", Page);
            Assert.Contains("PC를 지켜 주는 기능이니 끄지 마세요", Page);
            Assert.Contains("위험한 파일이라고 나오면 받지 말고", Page);
        }
    }
}
