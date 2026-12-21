using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomCompatibilityTests
{
    [Fact]
    public void Policy_DefaultOff_DeniesPermissiveTransferSyntaxesAndAcceptsMatrixSyntaxes()
    {
        var policy = new DicomCompatibilityPolicy(new DicomCompatibilityOptions());

        Assert.False(policy.PermissiveParsingEnabled);
        Assert.False(policy.IsCallerAllowed("LEGACY_SCU"));
        Assert.False(policy.IsPermissiveTransferSyntaxAllowed(
            DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID,
            "LEGACY_SCU"));
        Assert.True(policy.IsTransferSyntaxAccepted(
            DicomTransferSyntax.ImplicitVRLittleEndian.UID.UID,
            "LEGACY_SCU"));
        Assert.True(policy.IsTransferSyntaxAccepted(
            DicomTransferSyntax.JPEGLSLossless.UID.UID,
            "LEGACY_SCU"));
    }

    [Theory]
    [InlineData("LEGACY_SCU")]
    [InlineData("legacy_scu")]
    [InlineData("  LEGACY_SCU  ")]
    public void Policy_Enabled_AppliesOnlyToConfiguredCallingAeTitles(string callingAe)
    {
        var policy = CreatePolicy("LEGACY_SCU");

        Assert.True(policy.IsCallerAllowed(callingAe));
        Assert.True(policy.IsPermissiveTransferSyntaxAllowed(
            DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID,
            callingAe));
        Assert.False(policy.IsCallerAllowed("OTHER_SCU"));
        Assert.False(policy.IsPermissiveTransferSyntaxAllowed(
            DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID,
            "OTHER_SCU"));
    }

    [Fact]
    public void Policy_Enabled_UsesExplicitTransferSyntaxAllowList_WhenConfigured()
    {
        var policy = new DicomCompatibilityPolicy(new DicomCompatibilityOptions
        {
            PermissiveParsingEnabled = true,
            AllowedCallingAeTitles = ["LEGACY_SCU"],
            AllowedTransferSyntaxUids = [DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID],
        });

        Assert.True(policy.IsPermissiveTransferSyntaxAllowed(
            DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID,
            "LEGACY_SCU"));
        Assert.False(policy.IsPermissiveTransferSyntaxAllowed(
            DicomTransferSyntax.JPEGProcess14.UID.UID,
            "LEGACY_SCU"));
    }

    [Fact]
    public void Policy_VerificationContext_NeverAcceptsPermissiveSyntaxes()
    {
        var policy = CreatePolicy("LEGACY_SCU");

        var accepted = policy.GetAcceptedTransferSyntaxes(verification: true, "LEGACY_SCU");

        Assert.Equal(
            [DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian],
            accepted);
    }

    [Fact]
    public void Negotiator_DefaultOff_RejectsPermissiveTransferSyntax()
    {
        var association = new DicomAssociation("LEGACY_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.False(result.PermissiveModeUsed);
        Assert.Equal(
            DicomPresentationContextResult.RejectTransferSyntaxesNotSupported,
            association.PresentationContexts.Single().Result);
    }

    [Fact]
    public void Negotiator_EnabledForCaller_AcceptsPermissiveTransferSyntaxAndReportsUsage()
    {
        var association = new DicomAssociation("LEGACY_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW", CreatePolicy("LEGACY_SCU"));

        Assert.True(result.Accepted);
        Assert.True(result.PermissiveModeUsed);
        Assert.Equal(
            DicomPresentationContextResult.Accept,
            association.PresentationContexts.Single().Result);
        Assert.Equal(
            DicomTransferSyntax.DeflatedExplicitVRLittleEndian,
            association.PresentationContexts.Single().AcceptedTransferSyntax);
    }

    [Fact]
    public void Negotiator_EnabledForDifferentCaller_RejectsPermissiveTransferSyntax()
    {
        var association = new DicomAssociation("OTHER_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW", CreatePolicy("LEGACY_SCU"));

        Assert.False(result.Accepted);
        Assert.False(result.PermissiveModeUsed);
    }

    [Fact]
    public void Validator_DefaultOff_RejectsPermissiveTransferSyntax()
    {
        var path = CreateDeflatedFile();

        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.False(result.Success);
            Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validator_AllowsPermissiveTransferSyntax_OnlyForConfiguredCaller()
    {
        var path = CreateDeflatedFile();
        var policy = CreatePolicy("LEGACY_SCU");

        try
        {
            var allowed = DicomObjectValidator.ValidateFile(path, policy, "LEGACY_SCU");
            var denied = DicomObjectValidator.ValidateFile(path, policy, "OTHER_SCU");

            Assert.True(allowed.Success, $"ErrorCode={allowed.ErrorCode}");
            Assert.False(denied.Success);
            Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, denied.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Scp_DefaultOff_RejectsPermissiveTransferSyntaxWithoutIngestion()
    {
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion: ingestion, options: new DicomOptions());
        var path = CreateDeflatedFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateRequest(path));

            Assert.Equal(DicomStatus.StorageCannotUnderstand.Code, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Scp_EnabledForCaller_AcceptsPermissiveTransferSyntaxAndWritesAudit()
    {
        var ingestion = new FakeIngestionService();
        var auditWriter = new FakeAuditWriter();
        var scp = CreateScp(out _, ingestion, CreateOptions("SYNTHETIC_SCU"), auditWriter: auditWriter);
        var path = CreateDeflatedFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateRequest(path));

            Assert.Equal(DicomState.Success, response.Status.State);
            Assert.Equal(1, ingestion.CallCount);
            var auditEntry = Assert.Single(auditWriter.Entries);
            Assert.Equal("SYNTHETIC_SCU", auditEntry.Actor);
            Assert.Equal(DicomCompatibilityPolicy.PermissiveParsingAuditAction, auditEntry.Action);
            Assert.Equal(AuditOutcome.Success, auditEntry.Outcome);
            Assert.StartsWith("dicom_object:", auditEntry.Resource, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Scp_EnabledForOtherCaller_RejectsPermissiveTransferSyntax()
    {
        var ingestion = new FakeIngestionService();
        var auditWriter = new FakeAuditWriter();
        var scp = CreateScp(out _, ingestion, CreateOptions("OTHER_SCU"), auditWriter: auditWriter);
        var path = CreateDeflatedFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateRequest(path));

            Assert.Equal(DicomStatus.StorageCannotUnderstand.Code, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
            Assert.Empty(auditWriter.Entries);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Scp_PermissiveUsageWithoutAuditWriter_FailsClosed()
    {
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion, CreateOptions("SYNTHETIC_SCU"));
        var path = CreateDeflatedFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateRequest(path));

            Assert.Equal(DicomStatus.StorageCannotUnderstand.Code, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Scp_AssociationPermissiveAcceptance_WritesAuditEvent()
    {
        var auditWriter = new FakeAuditWriter();
        var scp = CreateScp(out _, options: CreateOptions("LEGACY_SCU"), auditWriter: auditWriter);
        var association = new DicomAssociation("LEGACY_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        Assert.Equal(
            DicomPresentationContextResult.Accept,
            association.PresentationContexts.Single().Result);
        var auditEntry = Assert.Single(auditWriter.Entries);
        Assert.Equal("LEGACY_SCU", auditEntry.Actor);
        Assert.Equal(DicomCompatibilityPolicy.PermissiveParsingAuditAction, auditEntry.Action);
        Assert.Equal("association:LEGACY_SCU", auditEntry.Resource);
    }

    [Fact]
    public async Task Scp_AssociationPermissiveAcceptance_RejectsWhenAuditWriteFails()
    {
        var auditWriter = new FakeAuditWriter { Exception = new InvalidOperationException("audit down") };
        var scp = CreateScp(out var stream, options: CreateOptions("LEGACY_SCU"), auditWriter: auditWriter);
        var association = new DicomAssociation("LEGACY_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        Assert.NotEmpty(stream.Bytes);
    }

    private static DicomCompatibilityPolicy CreatePolicy(string callingAe)
        => new(CreateOptions(callingAe).Compatibility);

    private static DicomOptions CreateOptions(string callingAe)
        => new()
        {
            Compatibility = new DicomCompatibilityOptions
            {
                PermissiveParsingEnabled = true,
                AllowedCallingAeTitles = [callingAe],
            },
        };

    private static string CreateDeflatedFile()
    {
        DicomRuntime.EnsureInitialized();
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-compat-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(
            new SyntheticDicomFixtureSpec { TransferSyntax = DicomTransferSyntax.DeflatedExplicitVRLittleEndian },
            path);
        return path;
    }

    private static DicomCStoreRequest CreateRequest(string path)
    {
        DicomRuntime.EnsureInitialized();
        return new DicomCStoreRequest(DicomFile.Open(path));
    }

    private static GatewayCStoreScp CreateScp(
        out FakeNetworkStream stream,
        ICStoreIngestionService? ingestion = null,
        DicomOptions? options = null,
        IAuditEventWriter? auditWriter = null)
    {
        DicomRuntime.EnsureInitialized();
        stream = new FakeNetworkStream();
        var dependencies = DicomRuntime.ServiceProvider.GetRequiredService<DicomServiceDependencies>();
        return new GatewayCStoreScp(
            stream,
            System.Text.Encoding.ASCII,
            NullLogger.Instance,
            dependencies,
            ingestion ?? new FakeIngestionService(),
            new NoopSpoolStorage(),
            options ?? new DicomOptions(),
            auditEventWriter: auditWriter);
    }

    private sealed class FakeNetworkStream : INetworkStream
    {
        private readonly MemoryStream _stream = new();

        public string RemoteHost => "127.0.0.1";

        public string LocalHost => "127.0.0.1";

        public int RemotePort => 11112;

        public int LocalPort => 11112;

        public byte[] Bytes => _stream.ToArray();

        public Stream AsStream() => _stream;

        public void Dispose() => _stream.Dispose();
    }

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public int CallCount { get; private set; }

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1));
        }
    }

    private sealed class FakeAuditWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Exception? Exception { get; set; }

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            if (Exception is not null)
            {
                throw Exception;
            }

            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopSpoolStorage : ISpoolStorage
    {
        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public string ResolvePath(string relativePath) => relativePath;
    }
}
