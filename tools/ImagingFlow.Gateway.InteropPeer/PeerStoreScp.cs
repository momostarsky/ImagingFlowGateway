using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.InteropPeer;

internal sealed class PeerStoreScpServer : DicomServer<PeerStoreScp>
{
    private readonly string _outputDirectory;
    private readonly Action<string> _onStored;

    public PeerStoreScpServer(
        DicomServerDependencies dependencies,
        string outputDirectory,
        Action<string> onStored)
        : base(dependencies)
    {
        _outputDirectory = outputDirectory;
        _onStored = onStored;
    }

    protected override PeerStoreScp CreateScp(INetworkStream stream)
    {
        var dependencies = ServiceScope.ServiceProvider.GetRequiredService<DicomServiceDependencies>();
        return new PeerStoreScp(
            stream,
            Encoding.ASCII,
            NullLogger.Instance,
            dependencies,
            _outputDirectory,
            _onStored);
    }
}

internal sealed class PeerStoreScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider
{
    private readonly string _outputDirectory;
    private readonly Action<string> _onStored;

    public PeerStoreScp(
        INetworkStream stream,
        Encoding fallbackEncoding,
        ILogger logger,
        DicomServiceDependencies dependencies,
        string outputDirectory,
        Action<string> onStored)
        : base(stream, fallbackEncoding, logger, dependencies)
    {
        _outputDirectory = outputDirectory;
        _onStored = onStored;
    }

    public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        ArgumentNullException.ThrowIfNull(association);
        foreach (var context in association.PresentationContexts)
        {
            var proposed = context.GetTransferSyntaxes().ToArray();
            if (proposed.Length == 0)
            {
                context.SetResult(DicomPresentationContextResult.RejectTransferSyntaxesNotSupported);
            }
            else
            {
                context.AcceptTransferSyntaxes(proposed);
            }
        }

        return SendAssociationAcceptAsync(association);
    }

    public Task OnReceiveAssociationReleaseRequestAsync()
        => SendAssociationReleaseResponseAsync();

    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
    {
        // Abort is expected when a client disconnects unexpectedly.
    }

    public void OnConnectionClosed(Exception exception)
    {
        // Connection close is expected during test teardown.
    }

    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));
    }

    public Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var file = request.File ?? throw new InvalidOperationException("C-STORE request did not contain a DICOM file.");
        var sopInstanceUid = file.Dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, "unknown");
        var targetPath = Path.Combine(_outputDirectory, $"{sopInstanceUid}-{Guid.NewGuid():N}.dcm");
        file.Save(targetPath);
        _onStored(targetPath);
        return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.Success));
    }

    public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception exception)
        => Task.CompletedTask;
}
