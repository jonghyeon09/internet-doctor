using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Judging
{
    public class ConditionsTests
    {
        static Measurements WithPc(Measurements m, System.Func<PcState, PcState> f) => m with { Pc = f(m.Pc) };

        [Theory]
        [InlineData(1.0, false)]
        [InlineData(1.01, true)]
        public void Upload_boundary(double mbps, bool expected) =>
            Assert.Equal(expected, Conditions.UpdateUploading(WithPc(Fakes.HealthyWired(), p => p with { Sharing = new UpdateSharing(mbps, 1, false) })));

        [Theory]
        [InlineData(5.0, false)]
        [InlineData(5.01, true)]
        public void Usage_boundary(double mbps, bool expected) =>
            Assert.Equal(expected, Conditions.AppUsageHigh(WithPc(Fakes.HealthyWired(), p => p with { UsageMbps = mbps })));

        [Theory]
        [InlineData(50, false)]
        [InlineData(49, true)]
        public void Wifi_signal_boundary(int signal, bool expected) =>
            Assert.Equal(expected, Conditions.WifiWeak(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(signal, false, false) }), false));

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void Band_24ghz_counts_only_with_slow_pc_router(bool pcRouterSlow, bool expected) =>
            Assert.Equal(expected, Conditions.WifiWeak(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(90, true, false) }), pcRouterSlow));

        [Fact]
        public void Cause_unreadable_cases()
        {
            Assert.False(Conditions.CauseUnreadable(Fakes.HealthyWired()));
            Assert.False(Conditions.CauseUnreadable(Fakes.HealthyWifi()));
            Assert.False(Conditions.CauseUnreadable(WithPc(Fakes.HealthyWired(), p => p with { Wifi = null })));
            Assert.True(Conditions.CauseUnreadable(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = null })));
            Assert.True(Conditions.CauseUnreadable(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(null, false, true) })));
            Assert.True(Conditions.CauseUnreadable(WithPc(Fakes.HealthyWired(), p => p with { AutoTuning = new AutoTuningInfo("unknown", false) })));
            Assert.True(Conditions.CauseUnreadable(WithPc(Fakes.HealthyWired(), p => p with { Sharing = new UpdateSharing(null, null, false) })));
        }

        [Fact]
        public void Wifi_weak_requires_the_active_adapter_to_be_wifi()
        {
            var cabled = WithPc(Fakes.HealthyWired(), p => p with { Wifi = new WifiInfo(10, true, false) });
            Assert.False(Conditions.WifiWeak(cabled, true));
            Assert.True(Conditions.WifiWeak(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(10, true, false) }), false));
        }

        [Fact]
        public void Unreadable_usage_is_not_a_cause_but_is_unreadable()
        {
            var m = WithPc(Fakes.HealthyWired(), p => p with { UsageMbps = null });
            Assert.False(Conditions.AppUsageHigh(m));
            Assert.False(Conditions.AnyOtherCause(m, false));
            Assert.True(Conditions.CauseUnreadable(m));
        }
    }
}
