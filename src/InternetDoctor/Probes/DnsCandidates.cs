using System.Collections.Generic;

namespace InternetDoctor.Probes
{
    internal static class DnsCandidates
    {
        internal sealed record Candidate(string Key, string[] V4, string[] V6);

        public static IReadOnlyList<Candidate> All { get; } = new[]
        {
            new Candidate("cloudflare", new[] { "1.1.1.1", "1.0.0.1" }, new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" }),
            new Candidate("google", new[] { "8.8.8.8", "8.8.4.4" }, new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }),
            new Candidate("kt", new[] { "168.126.63.1", "168.126.63.2" }, new string[0]),
        };
    }
}
