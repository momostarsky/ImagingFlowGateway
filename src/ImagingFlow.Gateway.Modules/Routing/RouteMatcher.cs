using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Routing;

/// <summary>
/// Evaluates a single route rule against received DICOM metadata.
/// </summary>
public static class RouteMatcher
{
    public static bool Matches(RouteRuleCondition condition, CStoreMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(metadata);

        if (condition.IsDefault)
        {
            return true;
        }

        var hasAnyCondition = false;

        if (!string.IsNullOrWhiteSpace(condition.SourceAeTitle))
        {
            hasAnyCondition = true;
            if (!string.Equals(condition.SourceAeTitle.Trim(), metadata.SourceAeTitle?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(condition.SopClassUid))
        {
            hasAnyCondition = true;
            if (!string.Equals(condition.SopClassUid.Trim(), metadata.SopClassUid?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(condition.Modality))
        {
            hasAnyCondition = true;
            if (!string.Equals(condition.Modality.Trim(), metadata.Modality?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(condition.StudyDescription))
        {
            hasAnyCondition = true;
            if (!string.Equals(condition.StudyDescription.Trim(), metadata.StudyDescription?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return hasAnyCondition;
    }
}
