namespace InternetDoctor.Model
{
    internal static class Thresholds
    {
        public const double GatewayWiredMs = 5;
        public const double GatewayWifiMs = 20;
        public const double IspExtraMs = 30;
        public const int LossCount = 2;
        public const int PingCount = 50;
        public const double MinDownloadMbps = 10;
        public const double EnoughLinkMbps = 50;
        public const double SiteMs = 300;
        public const int SlowSiteCount = 2;
        public const double DnsMs = 50;
        public const double DnsRatio = 0.5;
        public const double DnsGainMs = 30;
        public const double DnsDeadRatio = 0.5;
        public const double UploadMbps = 1;
        public const double UsageMbps = 5;
        public const double WifiSignal = 50;
        public const double CableMbps = 100;
        public const double DnsImprovedRatio = 0.3;
        public const double DnsImprovedMs = 20;
        public const double DownloadImprovedRatio = 0.2;
    }
}
