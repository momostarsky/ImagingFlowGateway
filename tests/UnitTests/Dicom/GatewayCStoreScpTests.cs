using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Ingestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class GatewayCStoreScpTests
{
    private static readonly DicomOptions DefaultOptions = new();

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_AcceptsMatchingAe_AndSupportedContext()
    {
        var scp = CreateScp(out var stream);
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        var context = association.PresentationContexts.Single();
        Assert.Equal(DicomPresentationContextResult.Accept, context.Result);
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, context.AcceptedTransferSyntax);
        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_AcceptsVerificationContext()
    {
        var scp = CreateScp(out _);
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.Verification,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        var context = association.PresentationContexts.Single();
        Assert.Equal(DicomPresentationContextResult.Accept, context.Result);
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, context.AcceptedTransferSyntax);
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_RejectsWrongCalledAe()
    {
        var scp = CreateScp(out var stream);
        var association = new DicomAssociation("TEST_SCU", "OTHER_AE");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        Assert.Equal(DicomPresentationContextResult.Proposed, association.PresentationContexts.Single().Result);
        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_RejectsWhenNoSupportedContext()
    {
        var scp = CreateScp(out var stream);
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.Parse("1.2.3.4.5.6.7.8.9"),
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        Assert.Equal(
            DicomPresentationContextResult.RejectAbstractSyntaxNotSupported,
            association.PresentationContexts.Single().Result);
        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_ThrowsForNullAssociation()
    {
        var scp = CreateScp(out _);

        await Assert.ThrowsAsync<ArgumentNullException>(() => scp.OnReceiveAssociationRequestAsync(null!));
    }

    [Fact]
    public async Task OnReceiveAssociationReleaseRequestAsync_WritesReleaseResponse()
    {
        var scp = CreateScp(out var stream);

        await scp.OnReceiveAssociationReleaseRequestAsync();

        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnCEchoRequestAsync_ReturnsSuccess()
    {
        var scp = CreateScp(out _);

        var response = await scp.OnCEchoRequestAsync(new DicomCEchoRequest());

        Assert.Equal(DicomState.Success, response.Status.State);
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsSuccess_WhenIngestionSucceeds()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 2),
        };
        var scp = CreateScp(out _, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var request = CreateCStoreRequest(path);

            var response = await scp.OnCStoreRequestAsync(request);

            Assert.Equal(DicomState.Success, response.Status.State);
            Assert.Equal(1, ingestion.CallCount);
            var received = Assert.IsType<CStoreIngestionRequest>(ingestion.LastRequest);
            Assert.Equal(path, received.TempFilePath);
            Assert.Equal(new FileInfo(path).Length, received.SizeBytes);
            Assert.Equal(ComputeSha256(path), received.Sha256);
            Assert.Equal(SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance, received.Metadata.SopInstanceUid);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(CStoreFailureKind.Validation, (ushort)0xC000)]
    [InlineData(CStoreFailureKind.Capacity, (ushort)0xA700)]
    [InlineData(CStoreFailureKind.Storage, (ushort)0x0110)]
    [InlineData(CStoreFailureKind.Routing, (ushort)0x0110)]
    [InlineData(CStoreFailureKind.Persistence, (ushort)0x0110)]
    public async Task OnCStoreRequestAsync_MapsIngestionFailure_ToDicomStatus(CStoreFailureKind kind, ushort expectedCode)
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(kind, "ERROR_CODE", "failure message"),
        };
        var scp = CreateScp(out _, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(expectedCode, response.Status.Code);
            Assert.Equal("failure message", response.Status.ErrorComment);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_RejectsWhenCalledAeMissing()
    {
        var scp = CreateScp(out var stream);
        var association = new DicomAssociation("TEST_SCU", null!);
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        Assert.Equal(DicomPresentationContextResult.Proposed, association.PresentationContexts.Single().Result);
        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnCStoreRequestAsync_RejectsWithOutOfResourcesAndDeletesTemp_WhenAdmissionDenied()
    {
        var admission = new FakeAdmissionControl
        {
            Result = StorageAdmissionResult.Rejected(new StorageAdmissionRejection(
                StorageAdmissionRejectionReason.StorageProtectionCritical,
                "STORAGE_PROTECTION_CRITICAL",
                "Storage protection status is Critical; reception is rejected.")),
        };
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion, admissionControl: admission);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(0xA700, response.Status.Code);
            Assert.Contains("Storage protection status is Critical", response.Status.ErrorComment, StringComparison.Ordinal);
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
    public async Task OnCStoreRequestAsync_CommitsLease_WhenIngestionSucceeds()
    {
        var lease = new FakeLease();
        var admission = new FakeAdmissionControl
        {
            Result = StorageAdmissionResult.Allowed(lease),
        };
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1),
        };
        var scp = CreateScp(out _, ingestion, admissionControl: admission);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Success, response.Status.State);
            Assert.Same(lease, ingestion.LastRequest!.ReservationLease);
            Assert.Equal(new FileInfo(path).Length, lease.CommittedBytes);
            Assert.Equal(0, lease.ReleaseCount);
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
    public async Task OnCStoreRequestAsync_ReleasesLease_WhenIngestionFails()
    {
        var lease = new FakeLease();
        var admission = new FakeAdmissionControl
        {
            Result = StorageAdmissionResult.Allowed(lease),
        };
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Capacity, "CAPACITY_EXHAUSTED", "capacity exhausted"),
        };
        var scp = CreateScp(out _, ingestion, admissionControl: admission);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(0xA700, response.Status.Code);
            Assert.Equal(0, lease.CommittedBytes);
            Assert.Equal(1, lease.ReleaseCount);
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
    public async Task OnCStoreRequestAsync_MaxObjectSize_WritesEventDeletesTempAndReleasesLease()
    {
        var lease = new FakeLease();
        var admission = new FakeAdmissionControl { Result = StorageAdmissionResult.Allowed(lease) };
        var storageEvents = new FakeStorageEventWriter();
        var options = new DicomOptions { MaxObjectSizeBytes = 10 };
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(
            out _,
            ingestion,
            options: options,
            admissionControl: admission,
            storageEventWriter: storageEvents);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(0xA700, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
            Assert.False(File.Exists(path));
            Assert.Equal(1, lease.ReleaseCount);
            var entry = Assert.Single(storageEvents.Entries);
            Assert.Equal(StorageProtectionEventType.CapacityRejected, entry.EventType);
            Assert.Equal(DicomIngestionValidator.MaxObjectSizeExceededErrorCode, entry.ReasonCode);
            Assert.NotNull(entry.SopInstanceUid);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Theory]
    [InlineData(CStoreFailureKind.Persistence, "PERSISTENCE_FAILED", (ushort)0x0110)]
    [InlineData(CStoreFailureKind.Storage, "SPOOL_WRITE_FAILED", (ushort)0x0110)]
    public async Task OnCStoreRequestAsync_StorageOrPersistenceFailure_WritesEventAndReleasesLease(
        CStoreFailureKind kind,
        string errorCode,
        ushort expectedStatus)
    {
        var lease = new FakeLease();
        var admission = new FakeAdmissionControl { Result = StorageAdmissionResult.Allowed(lease) };
        var storageEvents = new FakeStorageEventWriter();
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(kind, errorCode, "failure"),
        };
        var scp = CreateScp(
            out _,
            ingestion,
            admissionControl: admission,
            storageEventWriter: storageEvents);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(expectedStatus, response.Status.Code);
            Assert.Equal(1, lease.ReleaseCount);
            var entry = Assert.Single(storageEvents.Entries);
            Assert.Equal(StorageProtectionEventType.CapacityRejected, entry.EventType);
            Assert.Equal(errorCode, entry.ReasonCode);
            Assert.NotNull(entry.SopInstanceUid);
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
    public async Task OnCStoreRequestAsync_CapacityFailure_DeletesTempAndReleasesLease()
    {
        var lease = new FakeLease();
        var admission = new FakeAdmissionControl { Result = StorageAdmissionResult.Allowed(lease) };
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Capacity, "CAPACITY_EXHAUSTED", "capacity exhausted"),
        };
        var scp = CreateScp(out _, ingestion, admissionControl: admission);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(0xA700, response.Status.Code);
            Assert.False(File.Exists(path));
            Assert.Equal(1, lease.ReleaseCount);
            Assert.Equal(0, lease.CommittedBytes);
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
    public async Task OnCStoreRequestAsync_ReturnsFailure_WhenFileIsNull()
    {
        DicomRuntime.EnsureInitialized();
        var scp = CreateScp(out _);
        var command = new DicomDataset();
        command.Add(DicomTag.CommandField, (ushort)DicomCommandField.CStoreRequest);
        command.Add(DicomTag.MessageID, (ushort)1);
        command.Add(DicomTag.AffectedSOPClassUID, DicomUID.SecondaryCaptureImageStorage.UID);
        command.Add(DicomTag.AffectedSOPInstanceUID, "2.25.1");
        var request = new DicomCStoreRequest(command);

        var response = await scp.OnCStoreRequestAsync(request);

        Assert.Equal(DicomState.Failure, response.Status.State);
        Assert.Equal(DicomStatus.ProcessingFailure.Code, response.Status.Code);
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsFailure_WhenFileIsEmpty()
    {
        DicomRuntime.EnsureInitialized();
        var scp = CreateScp(out _);
        var emptyPath = Path.Combine(Path.GetTempPath(), $"ifgw-empty-{Guid.NewGuid():N}.dcm");
        File.WriteAllBytes(emptyPath, []);
        try
        {
            var file = new TestDicomFile(SyntheticDicomFixtureGenerator.CreateDataset(), new FellowOakDicom.IO.FileReference(emptyPath));
            var request = new DicomCStoreRequest(file);

            var response = await scp.OnCStoreRequestAsync(request);

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.ProcessingFailure.Code, response.Status.Code);
        }
        finally
        {
            File.Delete(emptyPath);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_UsesErrorCode_WhenIngestionFailureHasNoMessage()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Persistence, "PERSISTENCE_FAILED", null!),
        };
        var scp = CreateScp(out _, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal("PERSISTENCE_FAILED", response.Status.ErrorComment);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_UsesDefaultMessage_WhenIngestionFailureHasNoMessageOrCode()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Persistence, null!, null!),
        };
        var scp = CreateScp(out _, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal("C-STORE ingestion failed.", response.Status.ErrorComment);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsFailure_WhenFileReferenceMissing()
    {
        DicomRuntime.EnsureInitialized();
        var scp = CreateScp(out _);
        var file = new DicomFile(SyntheticDicomFixtureGenerator.CreateDataset());
        var request = new DicomCStoreRequest(file);

        var response = await scp.OnCStoreRequestAsync(request);

        Assert.Equal(DicomState.Failure, response.Status.State);
        Assert.Equal(DicomStatus.ProcessingFailure.Code, response.Status.Code);
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsOutOfResources_WhenObjectExceedsMaxSize()
    {
        var options = new DicomOptions { MaxObjectSizeBytes = 10 };
        var scp = CreateScp(out _, options: options);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.StorageStorageOutOfResources.Code, response.Status.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsFailure_WhenIngestionThrows()
    {
        var ingestion = new FakeIngestionService { Exception = new InvalidOperationException("boom") };
        var scp = CreateScp(out _, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.ProcessingFailure.Code, response.Status.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ThrowsForNullRequest()
    {
        var scp = CreateScp(out _);

        await Assert.ThrowsAsync<ArgumentNullException>(() => scp.OnCStoreRequestAsync(null!));
    }

    [Fact]
    public async Task OnCStoreRequestExceptionAsync_QuarantinesTempFile()
    {
        var spool = new FakeSpoolStorage();
        var scp = CreateScp(out _, spool: spool);
        var path = CreateSyntheticFile();
        try
        {
            await scp.OnCStoreRequestExceptionAsync(path, new InvalidOperationException("parse failed"));

            var quarantined = Assert.Single(spool.Quarantined);
            Assert.Equal(path, quarantined.Path);
            Assert.Equal("C_STORE_PARSE_FAILED", quarantined.Reason);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestExceptionAsync_IgnoresMissingFile()
    {
        var spool = new FakeSpoolStorage();
        var scp = CreateScp(out _, spool: spool);

        await scp.OnCStoreRequestExceptionAsync(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.dcm"), new InvalidOperationException("parse failed"));

        Assert.Empty(spool.Quarantined);
    }

    [Fact]
    public async Task OnCStoreRequestExceptionAsync_IgnoresQuarantineFailure()
    {
        var spool = new FakeSpoolStorage { QuarantineException = new IOException("disk full") };
        var scp = CreateScp(out _, spool: spool);
        var path = CreateSyntheticFile();
        try
        {
            await scp.OnCStoreRequestExceptionAsync(path, new InvalidOperationException("parse failed"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OnReceiveAbort_AndOnConnectionClosed_DoNotThrow()
    {
        var scp = CreateScp(out _);

        scp.OnReceiveAbort(DicomAbortSource.ServiceUser, DicomAbortReason.NotSpecified);
        scp.OnConnectionClosed(new InvalidOperationException("closed"));
        scp.OnConnectionClosed(null!);
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsSopClassNotSupported_WhenSopClassNotInMatrix()
    {
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion);
        var path = CreateUnsupportedSopClassFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.SOPClassNotSupported.Code, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsCannotUnderstand_WhenTransferSyntaxNotInMatrix()
    {
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion);
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scp-deflated-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(
            new SyntheticDicomFixtureSpec { TransferSyntax = DicomTransferSyntax.DeflatedExplicitVRLittleEndian },
            path);
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.StorageCannotUnderstand.Code, response.Status.Code);
            Assert.Equal(0, ingestion.CallCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_RejectsUnsupportedTransferSyntaxContext()
    {
        var scp = CreateScp(out var stream);
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        var context = association.PresentationContexts.Single();
        Assert.Equal(DicomPresentationContextResult.RejectTransferSyntaxesNotSupported, context.Result);
        Assert.NotEmpty(stream.Bytes);
    }

    [Fact]
    public async Task OnReceiveAssociationRequestAsync_AcceptsSupportedContext_AndRejectsUnsupportedOne()
    {
        var scp = CreateScp(out _);
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);
        association.PresentationContexts.Add(
            DicomUID.PatientRootQueryRetrieveInformationModelFind,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        var accepted = association.PresentationContexts.ElementAt(0);
        var rejected = association.PresentationContexts.ElementAt(1);
        Assert.Equal(DicomPresentationContextResult.Accept, accepted.Result);
        Assert.Equal(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported, rejected.Result);
    }

    [Theory]
    [InlineData(DicomObjectValidator.UnsupportedSopClassErrorCode, "0122")]
    [InlineData(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, "C000")]
    [InlineData(DicomObjectValidator.InvalidDicomFileErrorCode, "0110")]
    [InlineData("UNKNOWN_CODE", "0110")]
    [InlineData("", "0110")]
    public void MapObjectValidationStatus_MapsErrorCodeToDicomStatus(string errorCode, string expectedCode)
    {
        var status = GatewayCStoreScp.MapObjectValidationStatus(errorCode);

        Assert.Equal(expectedCode, status.Code.ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReturnsOutOfResources_WhenConcurrentStoreLimitReached()
    {
        using var limiter = new DicomResourceLimiter(1);
        Assert.True(limiter.TryAcquireStoreSlot());
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion, resourceLimiter: limiter);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(DicomStatus.StorageStorageOutOfResources.Code, response.Status.Code);
            Assert.Equal("Too many concurrent C-STORE requests are being processed.", response.Status.ErrorComment);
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
    public async Task OnCStoreRequestAsync_ReleasesStoreSlot_AfterSuccess()
    {
        using var limiter = new DicomResourceLimiter(1);
        var scp = CreateScp(out _, resourceLimiter: limiter);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Success, response.Status.State);
            Assert.Equal(1, limiter.AvailableStoreSlots);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_ReleasesStoreSlot_AfterFailure()
    {
        using var limiter = new DicomResourceLimiter(1);
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Persistence, "PERSISTENCE_FAILED", "db down"),
        };
        var scp = CreateScp(out _, ingestion, resourceLimiter: limiter);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomState.Failure, response.Status.State);
            Assert.Equal(1, limiter.AvailableStoreSlots);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnCStoreRequestAsync_DeletesTempFile_WhenObjectExceedsMaxSize()
    {
        var options = new DicomOptions { MaxObjectSizeBytes = 10 };
        var scp = CreateScp(out _, options: options);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomStatus.StorageStorageOutOfResources.Code, response.Status.Code);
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
    public async Task OnCStoreRequestAsync_DeletesTempFile_WhenValidationFails()
    {
        var ingestion = new FakeIngestionService();
        var scp = CreateScp(out _, ingestion);
        var path = CreateUnsupportedSopClassFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(CreateCStoreRequest(path));

            Assert.Equal(DicomStatus.SOPClassNotSupported.Code, response.Status.Code);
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
    public async Task OnCStoreRequestAsync_DeletesTempFile_WhenFileIsEmpty()
    {
        DicomRuntime.EnsureInitialized();
        var scp = CreateScp(out _);
        var emptyPath = Path.Combine(Path.GetTempPath(), $"ifgw-empty-{Guid.NewGuid():N}.dcm");
        File.WriteAllBytes(emptyPath, []);
        try
        {
            var file = new TestDicomFile(SyntheticDicomFixtureGenerator.CreateDataset(), new FellowOakDicom.IO.FileReference(emptyPath));
            var request = new DicomCStoreRequest(file);

            var response = await scp.OnCStoreRequestAsync(request);

            Assert.Equal(DicomStatus.ProcessingFailure.Code, response.Status.Code);
            Assert.False(File.Exists(emptyPath));
        }
        finally
        {
            if (File.Exists(emptyPath))
            {
                File.Delete(emptyPath);
            }
        }
    }

    private static string CreateUnsupportedSopClassFile()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.AddOrUpdate(DicomTag.SOPClassUID, DicomUID.PatientRootQueryRetrieveInformationModelFind);
        var file = new DicomFile(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.PatientRootQueryRetrieveInformationModelFind;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse(
            dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scp-sop-{Guid.NewGuid():N}.dcm");
        file.Save(path);
        return path;
    }

    private static GatewayCStoreScp CreateScp(
        out FakeNetworkStream stream,
        ICStoreIngestionService? ingestion = null,
        ISpoolStorage? spool = null,
        DicomOptions? options = null,
        DicomResourceLimiter? resourceLimiter = null,
        IStorageAdmissionControl? admissionControl = null,
        IStorageProtectionEventWriter? storageEventWriter = null)
    {
        DicomRuntime.EnsureInitialized();
        stream = new FakeNetworkStream();
        var dependencies = DicomRuntime.ServiceProvider.GetRequiredService<DicomServiceDependencies>();
        return new GatewayCStoreScp(
            stream,
            Encoding.ASCII,
            NullLogger.Instance,
            dependencies,
            ingestion ?? new FakeIngestionService(),
            spool ?? new FakeSpoolStorage(),
            options ?? DefaultOptions,
            resourceLimiter,
            admissionControl: admissionControl,
            storageEventWriter: storageEventWriter);
    }

    private static string CreateSyntheticFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scp-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        return path;
    }

    private static DicomCStoreRequest CreateCStoreRequest(string path)
    {
        DicomRuntime.EnsureInitialized();
        return new DicomCStoreRequest(DicomFile.Open(path));
    }

    private static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private sealed class TestDicomFile : DicomFile
    {
        public TestDicomFile(DicomDataset dataset, FellowOakDicom.IO.IFileReference file)
            : base(dataset)
        {
            File = file;
        }
    }

    private sealed class FakeStorageEventWriter : IStorageProtectionEventWriter
    {
        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAdmissionControl : IStorageAdmissionControl
    {
        public StorageAdmissionResult Result { get; set; } = StorageAdmissionResult.Rejected(new StorageAdmissionRejection(
            StorageAdmissionRejectionReason.InsufficientCapacity,
            "CAPACITY_RESERVATION_FAILED",
            "rejected"));

        public long ReservedBytes => 0;

        public bool IsEnabled => true;

        public Task<StorageAdmissionResult> TryBeginAsync(string? sopInstanceUid, CancellationToken cancellationToken)
            => Task.FromResult(Result);
    }

    private sealed class FakeLease : IStorageReservationLease
    {
        public Guid LeaseId { get; } = Guid.NewGuid();

        public long ReservedBytes => 0;

        public long WrittenBytes => 0;

        public bool IsActive => true;

        public int ReleaseCount { get; private set; }

        public long CommittedBytes { get; private set; }

        public Task<bool> EnsureCapacityAsync(long totalWrittenBytes, CancellationToken cancellationToken)
            => Task.FromResult(true);

        public void Commit(long actualBytes) => CommittedBytes = actualBytes;

        public void Release() => ReleaseCount++;

        public ValueTask DisposeAsync()
        {
            Release();
            return ValueTask.CompletedTask;
        }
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
        public CStoreIngestionResult Result { get; set; } = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1);

        public Exception? Exception { get; set; }

        public CStoreIngestionRequest? LastRequest { get; private set; }

        public int CallCount { get; private set; }

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSpoolStorage : ISpoolStorage
    {
        public List<(string Path, string Reason)> Quarantined { get; } = [];

        public Exception? QuarantineException { get; set; }

        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
        {
            if (QuarantineException is not null)
            {
                throw QuarantineException;
            }

            Quarantined.Add((sourcePath, reason));
            return Task.CompletedTask;
        }

        public string ResolvePath(string relativePath) => relativePath;
    }
}
