using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Security.Tls;
using ImagingFlow.Gateway.UnitTests.Security.Tls;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomTlsAdapterTests
{
    [Fact]
    public void Constructors_Throw_ForNullDependencies()
    {
        var provider = new StaticTlsCertificateProvider(null);
        var validator = new TlsCertificateValidator(provider, new RecordingTlsEventReporter());
        var reporter = new RecordingTlsEventReporter();

        Assert.Throws<ArgumentNullException>(() => new DicomTlsAcceptor(null!, validator, reporter));
        Assert.Throws<ArgumentNullException>(() => new DicomTlsAcceptor(provider, null!, reporter));
        Assert.Throws<ArgumentNullException>(() => new DicomTlsAcceptor(provider, validator, null!));
        Assert.Throws<ArgumentNullException>(() => new DicomTlsInitiator(null!, validator, reporter));
        Assert.Throws<ArgumentNullException>(() => new DicomTlsInitiator(provider, null!, reporter));
        Assert.Throws<ArgumentNullException>(() => new DicomTlsInitiator(provider, validator, null!));
    }

    [Fact]
    public void AcceptTls_Throws_ForNullStream()
    {
        var provider = new StaticTlsCertificateProvider(null);
        var acceptor = CreateAcceptor(provider, new RecordingTlsEventReporter(), out _);

        Assert.Throws<ArgumentNullException>(() => acceptor.AcceptTls(null!, "127.0.0.1", 11112));
    }

    [Fact]
    public void InitiateTls_Throws_ForNullStream()
    {
        var provider = new StaticTlsCertificateProvider(null);
        var initiator = CreateInitiator(provider, new RecordingTlsEventReporter(), out _);

        Assert.Throws<ArgumentNullException>(() => initiator.InitiateTls(null!, "localhost", 11112));
    }

    [Fact]
    public void AcceptTls_WithoutMaterial_ReportsNotConfiguredAndThrows()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = listener.AcceptTcpClient();
        var reporter = new RecordingTlsEventReporter();
        var acceptor = CreateAcceptor(new StaticTlsCertificateProvider(null), reporter, out _);

        var exception = Assert.Throws<AuthenticationException>(
            () => acceptor.AcceptTls(server.GetStream(), "127.0.0.1", 11112));

        Assert.Equal("TLS is not configured.", exception.Message);
        var failure = Assert.Single(reporter.HandshakeFailures);
        Assert.Equal("accept", failure.Stage);
        Assert.Equal("127.0.0.1", failure.RemoteAddress);
        Assert.Equal("TLS_NOT_CONFIGURED", failure.FailureCode);
    }

    [Fact]
    public void InitiateTls_WithoutMaterial_ReportsNotConfiguredAndThrows()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = listener.AcceptTcpClient();
        var reporter = new RecordingTlsEventReporter();
        var initiator = CreateInitiator(new StaticTlsCertificateProvider(null), reporter, out _);

        var exception = Assert.Throws<AuthenticationException>(
            () => initiator.InitiateTls(server.GetStream(), "localhost", 11112));

        Assert.Equal("TLS is not configured.", exception.Message);
        var failure = Assert.Single(reporter.HandshakeFailures);
        Assert.Equal("initiate", failure.Stage);
        Assert.Equal("localhost", failure.RemoteAddress);
        Assert.Equal("TLS_NOT_CONFIGURED", failure.FailureCode);
    }

    [Fact]
    public async Task AcceptTls_Succeeds_WhenClientConnectsWithoutCertificate()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var serverCertificate = TlsTestCertificates.CreateLeaf(
            root,
            request => TlsTestCertificates.AddDefaultSan(request));
        using var materialCertificate = TlsTestCertificates.CloneMaterial(
            TlsTestCertificates.CreateMaterial(serverCertificate, [root]));
        var provider = new StaticTlsCertificateProvider(
            TlsTestCertificates.CreateMaterial(materialCertificate, [root]));
        var reporter = new RecordingTlsEventReporter();
        var acceptor = CreateAcceptor(provider, reporter, out _);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var stream = acceptor.AcceptTls(tcp.GetStream(), "127.0.0.1", port);
            await Task.Yield();
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using (var ssl = new SslStream(
                   client.GetStream(),
                   leaveInnerStreamOpen: false,
                   PinCertificate(serverCertificate)))
        {
            await ssl.AuthenticateAsClientAsync("localhost");
        }

        await acceptTask;
        Assert.Empty(reporter.HandshakeFailures);
        Assert.Empty(reporter.CertificateRejections);
    }

    [Fact]
    public async Task AcceptTls_Succeeds_WhenClientPresentsTrustedCertificate()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var serverCertificate = TlsTestCertificates.CreateLeaf(
            root,
            request => TlsTestCertificates.AddDefaultSan(request));
        using var clientCertificate = TlsTestCertificates.CreateLeaf(root);
        var provider = new StaticTlsCertificateProvider(
            TlsTestCertificates.CreateMaterial(
                serverCertificate,
                [root],
                requireClientCertificate: true));
        var reporter = new RecordingTlsEventReporter();
        var acceptor = CreateAcceptor(provider, reporter, out _);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var stream = acceptor.AcceptTls(tcp.GetStream(), "127.0.0.1", port);
            await Task.Yield();
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using (var ssl = new SslStream(
                   client.GetStream(),
                   leaveInnerStreamOpen: false,
                   PinCertificate(serverCertificate)))
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                ClientCertificates = [clientCertificate],
            });
        }

        await acceptTask;
        Assert.Empty(reporter.HandshakeFailures);
        Assert.Empty(reporter.CertificateRejections);
    }

    [Fact]
    public async Task AcceptTls_Rejects_WhenClientCertificateRequiredButMissing()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var serverCertificate = TlsTestCertificates.CreateLeaf(
            root,
            request => TlsTestCertificates.AddDefaultSan(request));
        var provider = new StaticTlsCertificateProvider(
            TlsTestCertificates.CreateMaterial(
                serverCertificate,
                [root],
                requireClientCertificate: true));
        var reporter = new RecordingTlsEventReporter();
        var acceptor = CreateAcceptor(provider, reporter, out _);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var stream = acceptor.AcceptTls(tcp.GetStream(), "127.0.0.1", port);
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using (var ssl = new SslStream(
                   client.GetStream(),
                   leaveInnerStreamOpen: false,
                   PinCertificate(serverCertificate)))
        {
            await IgnoreCompletionAsync(() => ssl.AuthenticateAsClientAsync("localhost"));
        }

        await IgnoreCompletionAsync(() => acceptTask);
        Assert.Contains(reporter.CertificateRejections, item => item.FailureCode == "TLS_CERTIFICATE_MISSING");
        Assert.Contains(reporter.HandshakeFailures, item => item.FailureCode == "TLS_HANDSHAKE_FAILED");
    }

    [Fact]
    public async Task InitiateTls_Succeeds_WhenServerCertificateValid()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var serverCertificate = TlsTestCertificates.CreateLeaf(
            root,
            request => TlsTestCertificates.AddDefaultSan(request));
        var provider = new StaticTlsCertificateProvider(
            TlsTestCertificates.CreateMaterial(serverCertificate, [root]));
        var reporter = new RecordingTlsEventReporter();
        var initiator = CreateInitiator(provider, reporter, out _);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
            });
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var ssl = Assert.IsType<SslStream>(
            initiator.InitiateTls(client.GetStream(), "localhost", port));
        Assert.True(ssl.IsAuthenticated);

        await acceptTask;
        Assert.Empty(reporter.HandshakeFailures);
        Assert.Empty(reporter.CertificateRejections);
    }

    [Fact]
    public async Task InitiateTls_Fails_WhenServerCertificateUntrusted()
    {
        using var serverRoot = TlsTestCertificates.CreateRoot();
        using var clientRoot = TlsTestCertificates.CreateRoot();
        using var serverCertificate = TlsTestCertificates.CreateLeaf(
            serverRoot,
            request => TlsTestCertificates.AddDefaultSan(request));
        var provider = new StaticTlsCertificateProvider(
            TlsTestCertificates.CreateMaterial(serverCertificate, [clientRoot]));
        var reporter = new RecordingTlsEventReporter();
        var initiator = CreateInitiator(provider, reporter, out _);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
            });
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        Assert.ThrowsAny<Exception>(() => initiator.InitiateTls(client.GetStream(), "localhost", port));

        await IgnoreCompletionAsync(() => acceptTask);
        Assert.Contains(reporter.CertificateRejections, item => item.FailureCode == "TLS_CERTIFICATE_UNTRUSTED");
        Assert.Contains(reporter.HandshakeFailures, item => item.FailureCode == "TLS_HANDSHAKE_FAILED");
    }

    private static async Task IgnoreCompletionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // 握手失败时对端可能先完成本地阶段，等待任务收敛即可。
        }
    }

    private static DicomTlsAcceptor CreateAcceptor(
        ITlsCertificateProvider provider,
        RecordingTlsEventReporter reporter,
        out TlsCertificateValidator validator)
    {
        validator = new TlsCertificateValidator(provider, reporter);
        return new DicomTlsAcceptor(provider, validator, reporter);
    }

    private static DicomTlsInitiator CreateInitiator(
        ITlsCertificateProvider provider,
        RecordingTlsEventReporter reporter,
        out TlsCertificateValidator validator)
    {
        validator = new TlsCertificateValidator(provider, reporter);
        return new DicomTlsInitiator(provider, validator, reporter);
    }

    private static RemoteCertificateValidationCallback PinCertificate(X509Certificate2 expected)
    {
        var expectedHash = SHA256.HashData(expected.GetRawCertData());
        return (_, certificate, _, _) =>
        {
            if (certificate is null)
            {
                return false;
            }

            var actualHash = SHA256.HashData(certificate.GetRawCertData());
            return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
        };
    }
}
