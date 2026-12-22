using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Exposes the current Spool volume snapshot to admission control without coupling it to the Spool path.
/// </summary>
public sealed class SpoolVolumeCapacityProvider : IVolumeCapacityProvider
{
    private readonly ISpoolCapacityState _state;
    private readonly SpoolLayout _layout;

    public SpoolVolumeCapacityProvider(ISpoolCapacityState state, SpoolLayout layout)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
    }

    public string VolumeKey => _layout.SpoolPath;

    public StorageCapacitySnapshot? Current => _state.Current;
}
