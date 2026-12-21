using FellowOakDicom;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.Imaging.NativeCodec;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Initializes fo-dicom with the Efferent Health cross-platform native codecs.
/// </summary>
public static class DicomRuntime
{
    private static readonly object SyncRoot = new();
    private static IServiceProvider? _serviceProvider;
    private static bool _initialized;

    public static bool IsInitialized => Volatile.Read(ref _initialized);

    public static IServiceProvider ServiceProvider
    {
        get
        {
            EnsureInitialized();
            return _serviceProvider!;
        }
    }

    public static void EnsureInitialized()
    {
        if (Volatile.Read(ref _initialized))
        {
            return;
        }

        lock (SyncRoot)
        {
            if (_initialized)
            {
                return;
            }

            var services = new ServiceCollection();
            services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
            var provider = services.BuildServiceProvider();
            DicomSetupBuilder.UseServiceProvider(provider);

            _serviceProvider = provider;
            Volatile.Write(ref _initialized, true);
        }
    }

    public static T GetRequiredService<T>()
        where T : notnull
        => ServiceProvider.GetRequiredService<T>();

    public static ITranscoderManager GetTranscoderManager()
        => GetRequiredService<ITranscoderManager>();
}
