using FellowOakDicom;
using FellowOakDicom.Network;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Result of evaluating a DICOM association request against the gateway negotiation policy.
/// </summary>
public sealed record DicomAssociationNegotiationResult(
    bool Accepted,
    DicomRejectResult RejectResult,
    DicomRejectSource RejectSource,
    DicomRejectReason RejectReason,
    int AcceptedContextCount,
    int RejectedContextCount)
{
    public bool PermissiveModeUsed { get; init; }

    public static DicomAssociationNegotiationResult Accept(
        int acceptedContextCount,
        int rejectedContextCount,
        bool permissiveModeUsed = false)
        => new(
            true,
            DicomRejectResult.Permanent,
            DicomRejectSource.ServiceProviderACSE,
            DicomRejectReason.NoReasonGiven,
            acceptedContextCount,
            rejectedContextCount)
        {
            PermissiveModeUsed = permissiveModeUsed,
        };

    public static DicomAssociationNegotiationResult Reject(
        DicomRejectResult result,
        DicomRejectSource source,
        DicomRejectReason reason,
        int acceptedContextCount = 0,
        int rejectedContextCount = 0)
        => new(false, result, source, reason, acceptedContextCount, rejectedContextCount);
}

/// <summary>
/// Applies the gateway association negotiation policy: Called AE validation, SOP Class support,
/// Transfer Syntax support, and phase-specific rejection reasons.
/// </summary>
public static class DicomAssociationNegotiator
{
    public static DicomAssociationNegotiationResult Negotiate(
        DicomAssociation association,
        string expectedAeTitle,
        DicomCompatibilityPolicy? compatibilityPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(association);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAeTitle);

        if (!string.Equals(association.CalledAE?.Trim(), expectedAeTitle.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return DicomAssociationNegotiationResult.Reject(
                DicomRejectResult.Permanent,
                DicomRejectSource.ServiceUser,
                DicomRejectReason.CalledAENotRecognized);
        }

        var policy = compatibilityPolicy ?? new DicomCompatibilityPolicy(null);
        var acceptedContextCount = 0;
        var rejectedContextCount = 0;
        var permissiveModeUsed = false;

        foreach (var context in association.PresentationContexts)
        {
            if (DicomSopClassSupport.IsVerification(context.AbstractSyntax))
            {
                context.AcceptTransferSyntaxes(
                    DicomTransferSyntax.ExplicitVRLittleEndian,
                    DicomTransferSyntax.ImplicitVRLittleEndian);
            }
            else if (DicomSopClassSupport.IsSupportedStorageSopClass(context.AbstractSyntax))
            {
                var acceptedTransferSyntaxes = policy.GetAcceptedTransferSyntaxes(
                    verification: false,
                    association.CallingAE);
                context.AcceptTransferSyntaxes(acceptedTransferSyntaxes.ToArray());
            }
            else
            {
                context.SetResult(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported);
            }

            if (context.Result == DicomPresentationContextResult.Accept)
            {
                acceptedContextCount++;
                if (context.AcceptedTransferSyntax is not null
                    && !DicomTransferSyntaxSupport.IsSupportedTransferSyntax(context.AcceptedTransferSyntax.UID.UID))
                {
                    permissiveModeUsed = true;
                }
            }
            else
            {
                rejectedContextCount++;
            }
        }

        if (acceptedContextCount == 0)
        {
            return DicomAssociationNegotiationResult.Reject(
                DicomRejectResult.Permanent,
                DicomRejectSource.ServiceProviderPresentation,
                DicomRejectReason.NoReasonGiven,
                acceptedContextCount,
                rejectedContextCount);
        }

        return DicomAssociationNegotiationResult.Accept(
            acceptedContextCount,
            rejectedContextCount,
            permissiveModeUsed);
    }
}
