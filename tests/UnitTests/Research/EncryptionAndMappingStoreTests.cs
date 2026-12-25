using System.Security.Cryptography;
using System.Text;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Export;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class EncryptionAndMappingStoreTests
{
    [Fact]
    public void KeyFile_RoundTripsAndEnforcesFormatAndPermissions()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "keys", "mapping.key");
        var key = MappingEncryption.GenerateKey();
        Assert.Equal(32, key.Length);

        MappingEncryption.WriteKeyFile(path, key);
        Assert.Equal(key, MappingEncryption.LoadKeyFromFile(path));
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
            Assert.Throws<MappingKeyPermissionException>(() => MappingEncryption.LoadKeyFromFile(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead);
        }

        Assert.Throws<MappingKeyUnavailableException>(() => MappingEncryption.LoadKeyFromFile(Path.Combine(directory.Path, "missing.key")));
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.WriteAllText(path, "not-base64!");
        Assert.Throws<MappingKeyUnavailableException>(() => MappingEncryption.LoadKeyFromFile(path));
        File.WriteAllText(path, Convert.ToBase64String(new byte[16]));
        Assert.Throws<MappingKeyUnavailableException>(() => MappingEncryption.LoadKeyFromFile(path));
        Assert.Throws<ArgumentException>(() => MappingEncryption.WriteKeyFile(path, new byte[16]));
    }

    [Fact]
    public void Encryption_UsesAuthenticatedRandomizedCiphertextAndDerivesStableKeys()
    {
        var key = MappingEncryption.GenerateKey();
        var cipher1 = MappingEncryption.Encrypt(key, "MRN-12345678", "deident_mapping:job:patient:source");
        var cipher2 = MappingEncryption.Encrypt(key, "MRN-12345678", "deident_mapping:job:patient:source");
        Assert.StartsWith("v1:", cipher1, StringComparison.Ordinal);
        Assert.NotEqual(cipher1, cipher2);
        Assert.DoesNotContain("MRN-12345678", cipher1, StringComparison.Ordinal);
        Assert.Equal("MRN-12345678", MappingEncryption.Decrypt(key, cipher1, "deident_mapping:job:patient:source"));
        Assert.ThrowsAny<CryptographicException>(() => MappingEncryption.Decrypt(key, cipher1, "wrong-aad"));
        Assert.ThrowsAny<CryptographicException>(() => MappingEncryption.Decrypt(MappingEncryption.GenerateKey(), cipher1, "deident_mapping:job:patient:source"));
        Assert.Throws<CryptographicException>(() => MappingEncryption.Decrypt(key, "v2:abc", "aad"));
        Assert.Throws<CryptographicException>(() => MappingEncryption.Decrypt(key, "v1:***", "aad"));
        Assert.Throws<CryptographicException>(() => MappingEncryption.Decrypt(key, "v1:AAAA", "aad"));
        Assert.ThrowsAny<CryptographicException>(() => MappingEncryption.Decrypt(key, "v1:" + Convert.ToBase64String(new byte[40]), "aad"));
        Assert.Throws<ArgumentException>(() => MappingEncryption.Encrypt(new byte[16], "a", "b"));
        Assert.Throws<ArgumentException>(() => MappingEncryption.Decrypt(new byte[16], cipher1, "a"));

        Assert.Equal(MappingEncryption.ComputeIndex(key, "x"), MappingEncryption.ComputeIndex(key, "x"));
        Assert.NotEqual(MappingEncryption.ComputeIndex(key, "x"), MappingEncryption.ComputeIndex(key, "y"));
        var jobId = Guid.NewGuid();
        Assert.Equal(MappingEncryption.DeriveJobKey(key, jobId), MappingEncryption.DeriveJobKey(key, jobId));
        Assert.NotEqual(MappingEncryption.DeriveJobKey(key, jobId), MappingEncryption.DeriveJobKey(key, Guid.NewGuid()));
        Assert.Equal(32, MappingEncryption.DeriveSubkey(key, "purpose").Length);
        Assert.Equal(64, MappingEncryption.ComputeSha256Hex(Encoding.UTF8.GetBytes("abc")).Length);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", MappingEncryption.ComputeSha256Hex(Encoding.UTF8.GetBytes("abc")));
    }

    [Fact]
    public async Task MappingStore_EncryptsAtRestAndSupportsIndexedIdempotentLookup()
    {
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var jobId = Guid.NewGuid();

        var saved = await store.SaveAsync(jobId, DeidentEntityType.Patient, "MRN-12345678", "anon-key-1", CancellationToken.None);
        Assert.Equal("anon-key-1", saved);
        var again = await store.SaveAsync(jobId, DeidentEntityType.Patient, "MRN-12345678", "different", CancellationToken.None);
        Assert.Equal("anon-key-1", again);
        Assert.Equal("anon-key-1", await store.GetTargetAsync(jobId, DeidentEntityType.Patient, "MRN-12345678", CancellationToken.None));
        Assert.Null(await store.GetTargetAsync(jobId, DeidentEntityType.Sop, "MRN-12345678", CancellationToken.None));
        Assert.Null(await store.GetTargetAsync(Guid.NewGuid(), DeidentEntityType.Patient, "MRN-12345678", CancellationToken.None));

        await store.SaveAsync(jobId, DeidentEntityType.Sop, "1.2.3", "2.25.1", CancellationToken.None);
        var listed = await store.ListAsync(jobId, null, CancellationToken.None);
        Assert.Equal(2, listed.Count);
        Assert.Single(await store.ListAsync(jobId, DeidentEntityType.Sop, CancellationToken.None));
        var found = await store.FindByTargetAsync(jobId, DeidentEntityType.Sop, "2.25.1", CancellationToken.None);
        Assert.NotNull(found);
        Assert.Equal("1.2.3", found!.SourceKey);
        Assert.True(await store.ContainsTargetAsync(jobId, DeidentEntityType.Sop, "2.25.1", CancellationToken.None));
        Assert.False(await store.ContainsTargetAsync(jobId, DeidentEntityType.Sop, "2.25.2", CancellationToken.None));

        await using var context = database.CreateDbContext();
        var rows = await context.DeidentMappings.AsNoTracking().ToListAsync();
        Assert.All(rows, row =>
        {
            Assert.StartsWith("v1:", row.SourceKey, StringComparison.Ordinal);
            Assert.StartsWith("v1:", row.TargetValue, StringComparison.Ordinal);
            Assert.DoesNotContain("MRN-12345678", row.SourceKey, StringComparison.Ordinal);
            Assert.DoesNotContain("anon-key-1", row.TargetValue, StringComparison.Ordinal);
            Assert.Equal(64, row.SourceKeyHash.Length);
        });
    }

    [Fact]
    public async Task MappingKeyProvider_ResolvesRelativePathAndFailsClosedWhenMissing()
    {
        using var directory = new TemporaryDirectory();
        var options = new GatewayOptions { DataRootPath = directory.Path };
        var key = MappingEncryption.GenerateKey();
        MappingEncryption.WriteKeyFile(Path.Combine(directory.Path, "keys", "mapping.key"), key);

        var provider = new MappingKeyProvider(options, new ResearchOptions { MappingKeyPath = "keys/mapping.key" });
        Assert.Equal(key, provider.GetMappingKey());
        Assert.Equal(key, provider.GetMappingKey());

        var missing = new MappingKeyProvider(options, new ResearchOptions { MappingKeyPath = "keys/missing.key" });
        Assert.Throws<MappingKeyUnavailableException>(() => missing.GetMappingKey());
        var unconfigured = new MappingKeyProvider(options, new ResearchOptions());
        Assert.Throws<MappingKeyUnavailableException>(() => unconfigured.GetMappingKey());
    }

    [Fact]
    public async Task MappingAccessService_EnforcesRolesDefaultDisabledReidentifyAndAudits()
    {
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var audit = new TestAuditWriter();
        var jobId = Guid.NewGuid();
        await store.SaveAsync(jobId, DeidentEntityType.Patient, "MRN-12345678", "anon-key-1", CancellationToken.None);

        var options = new ResearchOptions();
        var service = new MappingAccessService(store, audit, options, TimeProvider.System);
        var denied = await service.ListAsync(jobId, null, "operator", ["operator"], CancellationToken.None);
        Assert.True(denied.Forbidden);
        Assert.Equal(MappingErrorCodes.MappingAccessDenied, denied.ErrorCode);
        Assert.Single(audit.Entries);
        Assert.Equal(ExportAuditActions.DeidentificationMappingAccess, audit.Entries[0].Action);
        Assert.Equal(AuditOutcome.Denied, audit.Entries[0].Outcome);

        var allowed = await service.ListAsync(jobId, DeidentEntityType.Patient, "admin", ["admin"], CancellationToken.None);
        Assert.True(allowed.Success);
        Assert.Single(allowed.Entries);
        Assert.Equal("MRN-12345678", allowed.Entries[0].SourceKey);
        Assert.Equal(2, audit.Entries.Count);

        var disabled = await service.ReidentifyAsync(jobId, DeidentEntityType.Patient, "anon-key-1", "admin", ["admin"], CancellationToken.None);
        Assert.True(disabled.Forbidden);
        Assert.Equal(MappingErrorCodes.ReidentifyDisabled, disabled.ErrorCode);
        Assert.Equal(3, audit.Entries.Count);
        Assert.Equal(ExportAuditActions.ReidentifyRequested, audit.Entries[2].Action);
        Assert.Equal(AuditOutcome.Denied, audit.Entries[2].Outcome);

        options.ReidentificationEnabled = true;
        var wrongRole = await service.ReidentifyAsync(jobId, DeidentEntityType.Patient, "anon-key-1", "operator", ["operator"], CancellationToken.None);
        Assert.True(wrongRole.Forbidden);
        Assert.Equal(MappingErrorCodes.MappingAccessDenied, wrongRole.ErrorCode);

        var notFound = await service.ReidentifyAsync(jobId, DeidentEntityType.Patient, "missing", "admin", ["admin"], CancellationToken.None);
        Assert.False(notFound.Success);
        Assert.Equal(MappingErrorCodes.ReidentifyNotFound, notFound.ErrorCode);

        var ok = await service.ReidentifyAsync(jobId, DeidentEntityType.Patient, "anon-key-1", "admin", ["admin"], CancellationToken.None);
        Assert.True(ok.Success);
        Assert.Equal("MRN-12345678", ok.SourceValue);
        Assert.Equal(AuditOutcome.Success, audit.Entries[^1].Outcome);
        Assert.Equal($"export_job:{jobId:D}", audit.Entries[^1].Resource);
        Assert.All(audit.Entries, entry =>
        {
            Assert.DoesNotContain("MRN-12345678", entry.Resource, StringComparison.Ordinal);
            Assert.DoesNotContain("anon-key-1", entry.Resource, StringComparison.Ordinal);
        });
        var empty = await service.ReidentifyAsync(jobId, DeidentEntityType.Patient, " ", "admin", ["admin"], CancellationToken.None);
        Assert.False(empty.Success);
        Assert.False(service.CanAccessMappings(["research_exporter"]));
        Assert.True(service.CanAccessMappings(["ADMIN"]));
    }
}
