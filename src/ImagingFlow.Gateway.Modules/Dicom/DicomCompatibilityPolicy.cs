using FellowOakDicom;
using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Evaluates the strict support matrix plus the opt-in permissive parsing policy scoped to
/// allow-listed Calling AE Titles. Permissive mode is off by default.
/// </summary>
public sealed class DicomCompatibilityPolicy
{
    public const string PermissiveParsingAuditAction = "PERMISSIVE_PARSING_USED";

    public static IReadOnlyList<DicomTransferSyntax> DefaultPermissiveTransferSyntaxes { get; } =
    [
        DicomTransferSyntax.DeflatedExplicitVRLittleEndian,
        DicomTransferSyntax.JPEGProcess2_4,
        DicomTransferSyntax.JPEGProcess14,
    ];

    private readonly bool _permissiveParsingEnabled;
    private readonly HashSet<string> _allowedCallingAeTitles;
    private readonly HashSet<string> _permissiveTransferSyntaxUids;

    public DicomCompatibilityPolicy(DicomCompatibilityOptions? options)
    {
        options ??= new DicomCompatibilityOptions();
        _permissiveParsingEnabled = options.PermissiveParsingEnabled;
        _allowedCallingAeTitles = new HashSet<string>(
            (options.AllowedCallingAeTitles ?? [])
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .Select(title => title.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var configuredSyntaxes = (options.AllowedTransferSyntaxUids ?? [])
            .Where(uid => !string.IsNullOrWhiteSpace(uid))
            .Select(uid => uid.Trim())
            .ToArray();
        var effectiveSyntaxes = configuredSyntaxes.Length > 0
            ? configuredSyntaxes
            : DefaultPermissiveTransferSyntaxes.Select(transferSyntax => transferSyntax.UID.UID).ToArray();

        _permissiveTransferSyntaxUids = new HashSet<string>(
            effectiveSyntaxes.Where(DicomTransferSyntaxSupport.IsKnown),
            StringComparer.Ordinal);
    }

    public bool PermissiveParsingEnabled => _permissiveParsingEnabled;

    public IReadOnlyCollection<string> AllowedCallingAeTitles => _allowedCallingAeTitles;

    public bool IsCallerAllowed(string? callingAeTitle)
    {
        if (!_permissiveParsingEnabled || string.IsNullOrWhiteSpace(callingAeTitle))
        {
            return false;
        }

        return _allowedCallingAeTitles.Contains(callingAeTitle.Trim());
    }

    public bool IsPermissiveTransferSyntax(string? transferSyntaxUid)
        => !string.IsNullOrWhiteSpace(transferSyntaxUid)
            && _permissiveTransferSyntaxUids.Contains(transferSyntaxUid.Trim());

    public bool IsPermissiveTransferSyntaxAllowed(string? transferSyntaxUid, string? callingAeTitle)
        => IsCallerAllowed(callingAeTitle) && IsPermissiveTransferSyntax(transferSyntaxUid);

    public bool IsTransferSyntaxAccepted(string? transferSyntaxUid, string? callingAeTitle)
        => DicomTransferSyntaxSupport.IsSupportedTransferSyntax(transferSyntaxUid)
            || IsPermissiveTransferSyntaxAllowed(transferSyntaxUid, callingAeTitle);

    public IReadOnlyList<DicomTransferSyntax> GetAcceptedTransferSyntaxes(bool verification, string? callingAeTitle)
    {
        if (verification)
        {
            return
            [
                DicomTransferSyntax.ExplicitVRLittleEndian,
                DicomTransferSyntax.ImplicitVRLittleEndian,
            ];
        }

        if (!IsCallerAllowed(callingAeTitle))
        {
            return DicomTransferSyntaxSupport.SupportedTransferSyntaxes;
        }

        var accepted = new List<DicomTransferSyntax>(DicomTransferSyntaxSupport.SupportedTransferSyntaxes);
        foreach (var uid in _permissiveTransferSyntaxUids)
        {
            if (DicomTransferSyntaxSupport.IsSupportedTransferSyntax(uid))
            {
                continue;
            }

            if (DicomTransferSyntaxSupport.TryParse(uid, out var transferSyntax) && transferSyntax is not null)
            {
                accepted.Add(transferSyntax);
            }
        }

        return accepted;
    }
}
