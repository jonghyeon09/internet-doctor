using System;
using System.IO;
using System.Text;
using InternetDoctor.Model;

namespace InternetDoctor.Ui
{
    /// <summary>마지막 검사 결과를 undo.json과 같은 폴더의 last-report.txt에 덮어쓴다. 메모장에서 열리도록 BOM이 있는 UTF-8이다.</summary>
    internal sealed class LastReportFile
    {
        public const string FileName = "last-report.txt";
        static readonly Encoding Utf8WithBom = new UTF8Encoding(true);
        readonly string _folder;
        readonly Func<Report, string> _text;

        public LastReportFile(string folder, Func<Report, string> text)
        {
            _folder = folder;
            _text = text;
        }

        public string Path => System.IO.Path.Combine(_folder, FileName);

        /// <summary>임시 파일에 다 쓴 뒤 바꿔 넣으므로 쓰다 멈춰도 이전 파일이 온전하다. 실패해도 예외를 내지 않는다(결과 화면과 무관하다).</summary>
        public bool TrySave(Report report)
        {
            string temp = Path + ".tmp";
            try
            {
                Directory.CreateDirectory(_folder);
                File.WriteAllText(temp, _text(report), Utf8WithBom);
                if (File.Exists(Path)) File.Replace(temp, Path, null);
                else File.Move(temp, Path);
                return true;
            }
            catch (Exception)
            {
                try { File.Delete(temp); } catch (Exception) { }
                return false;
            }
        }
    }
}
