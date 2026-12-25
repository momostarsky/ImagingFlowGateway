using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>从 dicom_object 与 storage_object 读取科研筛选所需的目录事实。</summary>
public sealed class ResearchObjectCatalog : IResearchObjectCatalog
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;
    private readonly GatewayOptions _gatewayOptions;

    public ResearchObjectCatalog(
        IDbContextFactory<GatewayDbContext> contextFactory,
        GatewayOptions gatewayOptions)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _gatewayOptions = gatewayOptions ?? throw new ArgumentNullException(nameof(gatewayOptions));
    }

    public async Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await (
                from dicom in context.DicomObjects.AsNoTracking()
                join storage in context.StorageObjects.AsNoTracking()
                    on dicom.Id equals storage.ObjectId into storageGroup
                from storage in storageGroup.DefaultIfEmpty()
                orderby dicom.Id
                select new
                {
                    dicom.Id,
                    dicom.SopInstanceUid,
                    dicom.SopClassUid,
                    dicom.StudyUid,
                    dicom.SeriesUid,
                    dicom.Modality,
                    dicom.BodyPartExamined,
                    dicom.StudyDate,
                    dicom.SeriesDate,
                    dicom.SourceAeTitle,
                    dicom.ReceivedAt,
                    dicom.RoutingStatus,
                    dicom.FilePath,
                    dicom.Size,
                    dicom.Checksum,
                    LocalStorageStatus = (LocalStorageStatus?)storage!.LocalStorageStatus,
                    ArchiveStatus = (ArchiveStatus?)storage!.ArchiveStatus,
                    LocalPath = storage != null ? storage.LocalPath : dicom.FilePath,
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var root = Path.GetFullPath(_gatewayOptions.DataRootPath);
        var facts = new List<ResearchObjectFact>(rows.Count);
        foreach (var row in rows)
        {
            var fileExists = false;
            if (!string.IsNullOrWhiteSpace(row.LocalPath) && !Path.IsPathRooted(row.LocalPath))
            {
                var fullPath = Path.GetFullPath(Path.Combine(root, row.LocalPath));
                if (fullPath.StartsWith(root, StringComparison.Ordinal))
                {
                    fileExists = File.Exists(fullPath);
                }
            }

            facts.Add(new ResearchObjectFact(
                row.Id,
                row.SopInstanceUid,
                row.SopClassUid,
                row.StudyUid,
                row.SeriesUid,
                row.Modality,
                row.BodyPartExamined,
                row.StudyDate,
                row.SeriesDate,
                row.SourceAeTitle,
                row.ReceivedAt,
                row.RoutingStatus,
                row.LocalStorageStatus,
                row.ArchiveStatus,
                row.Size,
                row.Checksum,
                fileExists,
                row.LocalPath ?? string.Empty));
        }

        return facts;
    }
}
