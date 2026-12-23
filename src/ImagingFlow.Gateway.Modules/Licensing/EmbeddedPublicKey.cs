namespace ImagingFlow.Gateway.Licensing;

/// <summary>
/// 内置 Ed25519 发布公钥（32 字节原始公钥的 Base64）；对应私钥由离线签发流程保管，不进入仓库。
/// </summary>
public static class EmbeddedPublicKey
{
    public const string Base64 = "EzuAtXLQhnez+JkUT+NM6NQb7hQP/5bXD//bm5R6v2Q=";
}
