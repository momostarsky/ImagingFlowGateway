using System.Text;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Ingestion;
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
    private readonly DicomResourceLimiter _resourceLimiter;
    private readonly IAuditEventWriter? _auditEventWriter;
    private readonly IIngestionValidator _ingestionValidator;

    public GatewayCStoreScpServer(
        DicomServerDependencies dependencies,
        ICStoreIngestionService ingestionService,
        ISpoolStorage spoolStorage,
        DicomOptions options,
        DicomResourceLimiter? resourceLimiter = null,
        IAuditEventWriter? auditEventWriter = null,
        IIngestionValidator? ingestionValidator = null)
        : base(dependencies)
    {
        ArgumentNullException.ThrowIfNull(ingestionService);
        ArgumentNullException.ThrowIfNull(spoolStorage);
        ArgumentNullException.ThrowIfNull(options);

        _ingestionService = ingestionService;
        _spoolStorage = spoolStorage;
        _options = options;
        _resourceLimiter = resourceLimiter ?? new DicomResourceLimiter(options.MaxConcurrentStores);
        _auditEventWriter = auditEventWriter;
        _ingestionValidator = ingestionValidator ?? new DicomIngestionValidator(options);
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
            _options,
            _resourceLimiter,
            _auditEventWriter,
            _ingestionValidator);
    }
}
