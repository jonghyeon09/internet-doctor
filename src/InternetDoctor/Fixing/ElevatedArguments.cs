using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace InternetDoctor.Fixing
{
    /// <summary>권한 쪽을 띄우는 인수. --elevated [파이프 번호] [인터넷이 됐는지 0|1] [작업]...</summary>
    internal sealed record ElevatedArguments(string Pipe, bool WasOnline, IReadOnlyList<string> Ops)
    {
        public const string Switch = "--elevated";
        const int FixedCount = 3;

        public static string PipeName(string id) => "InternetDoctor." + id;

        /// <summary>정해진 모양이 아니면 null. 작업의 내용은 ElevatedHost.ExecuteAsync가 검사한다.</summary>
        public static ElevatedArguments? TryParse(IReadOnlyList<string> args)
        {
            if (args.Count <= FixedCount || args[0] != Switch) return null;
            // 빈칸이나 대문자가 섞인 모양도 해석되므로 다시 쓴 것과 같은지 본다
            if (!Guid.TryParseExact(args[1], "N", out var id) || id.ToString("N") != args[1]) return null;
            if (args[2] != "0" && args[2] != "1") return null;
            return new ElevatedArguments(args[1], args[2] == "1", args.Skip(FixedCount).ToArray());
        }

        public string ToCommandLine() => string.Join(" ", new[] { Switch, Pipe, WasOnline ? "1" : "0" }.Concat(Ops).Select(Quote));

        /// <summary>윈도우(CommandLineToArgvW)가 나눈 결과가 원래 글자와 같게 감싼다.</summary>
        static string Quote(string argument)
        {
            if (argument.IndexOf('\0') >= 0) throw new ArgumentException("argument cannot hold a null character", nameof(argument));
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in argument)
            {
                // 역슬래시는 따옴표 앞에 있을 때만 두 배로 쓴다
                if (c == '"') quoted.Append('\\', slashes + 1);
                slashes = c == '\\' ? slashes + 1 : 0;
                quoted.Append(c);
            }
            return quoted.Append('\\', slashes).Append('"').ToString();
        }
    }
}
