using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Security;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>从 Research:MappingKeyPath 读取映射主密钥（相对路径基于数据根目录）。</summary>
public sealed class MappingKeyProvider : IMappingKeyProvider
{
    private readonly GatewayOptions _gatewayOptions;
    private readonly ResearchOptions _researchOptions;
    private readonly object _sync = new();
    private byte[]? _cachedKey;

    public MappingKeyProvider(GatewayOptions gatewayOptions, ResearchOptions researchOptions)
    {
        _gatewayOptions = gatewayOptions ?? throw new ArgumentNullException(nameof(gatewayOptions));
        _researchOptions = researchOptions ?? throw new ArgumentNullException(nameof(researchOptions));
    }

    public byte[] GetMappingKey()
    {
        lock (_sync)
        {
            if (_cachedKey is not null)
            {
                return _cachedKey;
            }

            if (string.IsNullOrWhiteSpace(_researchOptions.MappingKeyPath))
            {
                throw new MappingKeyUnavailableException("Research:MappingKeyPath 未配置。");
            }

            var path = Path.IsPathRooted(_researchOptions.MappingKeyPath)
                ? _researchOptions.MappingKeyPath
                : Path.Combine(_gatewayOptions.DataRootPath, _researchOptions.MappingKeyPath);
            _cachedKey = MappingEncryption.LoadKeyFromFile(path);
            return _cachedKey;
        }
    }
}
