using System.Threading.Tasks;
using InternetDoctor.Model;

namespace InternetDoctor.Fixing
{
    /// <summary>고칠 수 있는 설정. 되돌릴 값은 추측이면 안 되므로 읽지 못하면 예외다(측정 쪽처럼 안전한 값으로 바꾸지 않는다).</summary>
    internal interface ISettings
    {
        bool AdapterExists(string id);
        /// <summary>직접 정한 주소는 설정에 적힌 그대로, 자동이면 지금 쓰는 주소.</summary>
        DnsConfig ReadDns(string id);
        /// <summary>어댑터에서 IPv6를 쓸 수 있는지. 꺼져 있으면 IPv6 DNS는 바꿀 수 없다.</summary>
        bool IsIpv6Enabled(string id);
        string ReadAutoTuning();
        int? ReadSharingMode();
        bool ReadProxyEnabled();
        /// <summary>설정에 적힌 프록시 주소 그대로. 정하지 않았으면 빈 글자.</summary>
        string ReadProxyServer();
        /// <summary>바꾸고 다시 읽어 확인한다. 실패하면 처음 값으로 돌려놓기를 시도한 뒤 SettingChangeException을 던진다.</summary>
        void Apply(FixOp op);
        Task<bool> IsOnlineAsync();
    }
}
