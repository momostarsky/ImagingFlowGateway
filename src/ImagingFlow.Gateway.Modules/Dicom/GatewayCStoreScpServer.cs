using System.Text;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// DICOM server that creates <see cref="GatewayCStoreScp"/> instances with the gateway ingestion services.
/// </summary>
public sealed class GatewayCStoreScpServer : DicomServer<GatewayCStoreScp>
{
    private readonly ICStoreIngestionService _ingestionService;
    private readonly ISpoolStorage _spoolStorage;
    private readonly DicomOptions _options;

    public GatewayCStoreScpServer(
        DicomServerDependencies dependencies,
        ICStoreIngestionService ingestionService,
        ISpoolStorage spoolStorage,
        DicomOptions options)
        : base(dependencies)
    {
        ArgumentNullException.ThrowIfNull(ingestionService);
        ArgumentNullException.ThrowIfNull(spoolStorage);
        ArgumentNullException.ThrowIfNull(options);

        _ingestionService = ingestionService;
        _spoolStorage = spoolStorage;
        _options = options;
    }

    protected override GatewayCStoreScp CreateScp(INetworkStream stream)
    {
        var dependencies = ServiceScope.ServiceProvider.GetRequiredService<DicomServiceDependencies>();
        return new GatewayCStoreScp(
            stream,
            Encoding.ASCII,
            Logger,
            dependencies,
            _ingestionService,
            _spoolStorage,
            _options);
    }
}
