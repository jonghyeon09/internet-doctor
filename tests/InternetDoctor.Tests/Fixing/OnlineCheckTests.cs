using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>묻는 일은 가짜로 바꿔, 네트워크 없이 답을 모으는 규칙만 본다.</summary>
    public class OnlineCheckTests
    {
        static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);
        static Task<bool?> Ask(Func<string, bool> answers, TimeSpan? limit = null) => OnlineCheck.NamesResolveAsync(CancellationToken.None, answers, limit);

        [Fact]
        public async Task One_name_is_enough_and_only_real_failures_count_as_failing()
        {
            Assert.True(await Ask(_ => true));
            Assert.True(await Ask(host => host == SiteProbe.Hosts.Last()));
            Assert.False(await Ask(_ => false));
            Assert.Null(await Ask(_ => throw new DllNotFoundException()));
            Assert.Null(await Ask(host => host == SiteProbe.Hosts[0] ? throw new DllNotFoundException() : false));
        }

        [Fact]
        public async Task No_answer_in_time_is_a_failure()
        {
            using (var gate = new ManualResetEventSlim())
            {
                Assert.False(await Ask(_ => gate.Wait(5000), Short));
                gate.Set();
            }
        }

        [Fact]
        public async Task Cancel_throws() =>
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OnlineCheck.NamesResolveAsync(new CancellationToken(true), _ => true));

        [Fact]
        [Trait("Category", "Live")]
        public async Task Names_resolve_on_this_pc() => Assert.True(await OnlineCheck.NamesResolveAsync(CancellationToken.None));
    }
}
