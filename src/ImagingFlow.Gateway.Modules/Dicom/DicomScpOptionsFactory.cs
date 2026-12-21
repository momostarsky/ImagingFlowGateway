using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Builds fo-dicom server and service options from the gateway DICOM configuration.
/// </summary>
public static class DicomScpOptionsFactory
{
    public const uint DefaultMaxPduLength = 262144;

    public static DicomServerOptions CreateServerOptions(DicomOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new DicomServerOptions
        {
            MaxClientsAllowed = options.MaxClientsAllowed,
        };
    }

    public static DicomServiceOptions CreateServiceOptions(DicomOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new DicomServiceOptions
        {
            RequestTimeout = TimeSpan.FromSeconds(options.DeliveryRequestTimeoutSeconds),
            MaxPDULength = DefaultMaxPduLength,
        };
    }
}
