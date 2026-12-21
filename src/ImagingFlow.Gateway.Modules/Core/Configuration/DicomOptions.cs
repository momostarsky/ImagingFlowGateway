namespace ImagingFlow.Gateway.Core.Configuration;

public sealed class DicomOptions
{
    public const string SectionName = "Dicom";

    public string ListenIpAddress { get; set; } = "0.0.0.0";

    public int ListenPort { get; set; } = 11112;

    public string AeTitle { get; set; } = "IMAGINGFLOW";

    public long MaxObjectSizeBytes { get; set; } = 512L * 1024 * 1024;

    public int MaxClientsAllowed { get; set; } = 16;

    public int DeliveryPollIntervalSeconds { get; set; } = 2;

    public int DeliveryMaxAttempts { get; set; } = 5;

    public int DeliveryRequestTimeoutSeconds { get; set; } = 30;
}
