using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 读取已验证归档副本作为恢复候选（仅 status=Verified 且 verified_at 非空）。
/// </summary>
public sealed class RestoreCandidateSource : IRestoreCandidateSource
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public RestoreCandidateSource(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<RestoreSourceCandidate>> GetVerifiedCandidatesAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query =
            from copy in context.ArchiveCopies.AsNoTracking()
            join dicom in context.DicomObjects.AsNoTracking() on copy.ObjectId equals dicom.Id
            where copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt != null
            select new { copy, dicom };
        if (!string.IsNullOrWhiteSpace(studyInstanceUid))
        {
            var study = studyInstanceUid.Trim();
            query = query.Where(item => item.dicom.StudyUid == study);
        }

        if (!string.IsNullOrWhiteSpace(seriesInstanceUid))
        {
            var series = seriesInstanceUid.Trim();
            query = query.Where(item => item.dicom.SeriesUid == series);
        }

        var rows = await query
            .OrderBy(item => item.dicom.SopInstanceUid)
            .ThenBy(item => item.copy.Id)
            .Select(item => new RestoreSourceCandidate(
                item.copy.Id,
                item.copy.ObjectId,
                item.dicom.SopInstanceUid,
                item.dicom.StudyUid,
                item.dicom.SeriesUid,
                item.dicom.SopClassUid,
                item.dicom.Modality,
                item.dicom.SourceAeTitle,
                item.copy.RemotePath,
                item.copy.Size,
                item.copy.Checksum,
                item.dicom.FilePath))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows;
    }
}
