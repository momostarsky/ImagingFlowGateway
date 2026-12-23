using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class DicomNode
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string AeTitle { get; set; } = string.Empty;

    public string? Host { get; set; }

    public int Port { get; set; }

    public DicomNodeRole Role { get; set; } = DicomNodeRole.Remote;

    public bool Enabled { get; set; } = true;

    public bool UseTls { get; set; }
}
