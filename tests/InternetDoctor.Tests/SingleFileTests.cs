using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Xunit;

namespace InternetDoctor.Tests
{
    /// <summary>친구에게는 exe 하나만 준다. 옆에 다른 파일이 없어도 실행되어야 한다.</summary>
    public class SingleFileTests
    {
        static readonly Assembly Exe = typeof(Program).Assembly;

        [Fact]
        public void Exe_references_only_framework_assemblies()
        {
            Assert.EndsWith("InternetDoctor.exe", Exe.Location);
            Assert.NotEmpty(Exe.GetReferencedAssemblies());
            Assert.Empty(OutsideWindows(Exe));
            // 이 검사가 윈도우에 없는 어셈블리를 정말 알아보는지
            Assert.Contains("xunit.core", OutsideWindows(typeof(SingleFileTests).Assembly));
        }

        [Fact]
        public void File_properties_name_the_product_and_nobody()
        {
            var info = FileVersionInfo.GetVersionInfo(Exe.Location);
            Assert.Equal(("인터넷 진단", "인터넷 진단", "1.0.0", "1.0.0.0"), (info.ProductName, info.FileDescription, info.ProductVersion, info.FileVersion));
            Assert.Equal("", (info.CompanyName + info.LegalCopyright + info.LegalTrademarks + info.Comments).Trim());
        }

        static string[] OutsideWindows(Assembly assembly) =>
            assembly.GetReferencedAssemblies().Where(name => !Assembly.Load(name).GlobalAssemblyCache).Select(name => name.Name).ToArray();
    }
}
