using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomScpOptionsFactoryTests
{
    [Fact]
    public void CreateServerOptions_MapsMaxClientsAllowed()
    {
        var options = new DicomOptions { MaxClientsAllowed = 7 };

        var serverOptions = DicomScpOptionsFactory.CreateServerOptions(options);

        Assert.Equal(7, serverOptions.MaxClientsAllowed);
    }

    [Fact]
    public void CreateServiceOptions_MapsRequestTimeoutAndMaxPduLength()
    {
        var options = new DicomOptions { DeliveryRequestTimeoutSeconds = 12 };

        var serviceOptions = DicomScpOptionsFactory.CreateServiceOptions(options);

        Assert.Equal(TimeSpan.FromSeconds(12), serviceOptions.RequestTimeout);
        Assert.Equal(DicomScpOptionsFactory.DefaultMaxPduLength, serviceOptions.MaxPDULength);
    }

    [Fact]
    public void CreateServerOptions_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DicomScpOptionsFactory.CreateServerOptions(null!));
    }

    [Fact]
    public void CreateServiceOptions_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DicomScpOptionsFactory.CreateServiceOptions(null!));
    }
}
