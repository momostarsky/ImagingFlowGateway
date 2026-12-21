namespace ImagingFlow.Gateway.Core.Configuration;

public sealed class DicomOptions
{
    public const string SectionName = "Dicom";

    public string ListenIpAddress { get; set; } = "0.0.0.0";

    public int ListenPort { get; set; } = 11112;

    public string AeTitle { get; set; } = "IMAGINGFLOW";

    public long MaxObjectSizeBytes { get; set; } = 512L * 1024 * 1024;

    public int MaxClientsAllowed { get; set; } = 16;

    public int MaxConcurrentStores { get; set; } = 8;

    public int DeliveryPollIntervalSeconds { get; set; } = 2;

    public int DeliveryMaxAttempts { get; set; } = 5;

    public int DeliveryRequestTimeoutSeconds { get; set; } = 30;

    public DicomCompatibilityOptions Compatibility { get; set; } = new();
}

/// <summary>
/// Opt-in legacy compatibility policy. Permissive parsing is disabled by default and must be
/// restricted to explicitly listed calling AE Titles (nodes/sources).
/// </summary>
public sealed class DicomCompatibilityOptions
{
    public bool PermissiveParsingEnabled { get; set; }

    public IList<string> AllowedCallingAeTitles { get; set; } = new List<string>();

    public IList<string> AllowedTransferSyntaxUids { get; set; } = new List<string>();
}
