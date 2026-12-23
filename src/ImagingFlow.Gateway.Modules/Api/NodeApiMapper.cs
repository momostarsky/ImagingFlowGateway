using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Maps node API payloads to Core contracts and back.
/// </summary>
public static class NodeApiMapper
{
    public static bool TryMapCreate(
        NodeWriteRequest? request,
        out DicomNodeRegistration? registration,
        out IReadOnlyList<string> errors)
    {
        registration = null;

        if (request is null)
        {
            errors = ["Request body is required."];
            return false;
        }

        if (!TryParseRole(request.Role, out var role, out var roleError))
        {
            errors = [roleError];
            return false;
        }

        registration = new DicomNodeRegistration
        {
            Name = request.Name ?? string.Empty,
            AeTitle = request.AeTitle ?? string.Empty,
            Host = request.Host,
            Port = request.Port,
            Role = role,
            Enabled = request.Enabled ?? true,
            UseTls = request.UseTls ?? false,
        };
        errors = [];
        return true;
    }

    public static bool TryMapUpdate(
        NodeWriteRequest? request,
        out DicomNodeUpdate? update,
        out IReadOnlyList<string> errors)
    {
        update = null;

        if (request is null)
        {
            errors = ["Request body is required."];
            return false;
        }

        if (!TryParseRole(request.Role, out var role, out var roleError))
        {
            errors = [roleError];
            return false;
        }

        update = new DicomNodeUpdate
        {
            Name = request.Name ?? string.Empty,
            AeTitle = request.AeTitle ?? string.Empty,
            Host = request.Host,
            Port = request.Port,
            Role = role,
            Enabled = request.Enabled ?? true,
            UseTls = request.UseTls ?? false,
        };
        errors = [];
        return true;
    }

    public static bool TryParseListQuery(
        string? page,
        string? pageSize,
        string? sort,
        out PageRequest? request,
        out NodeSortField sortField,
        out bool sortDescending,
        out IReadOnlyList<string> errors)
    {
        var validationErrors = new List<string>();
        var valid = Pagination.TryParse(page, pageSize, validationErrors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
            sort,
            NodeSortField.Name,
            defaultDescending: false,
            out sortField,
            out sortDescending,
            out var sortError))
        {
            validationErrors.Add(sortError!);
            valid = false;
        }

        request = valid ? new PageRequest(parsedPage, parsedPageSize) : null;
        errors = validationErrors;
        return valid;
    }

    public static PagedResponse<NodeResponse> ToPagedResponse(
        IReadOnlyList<DicomNodeDetails> nodes,
        PageRequest request,
        NodeSortField sortField,
        bool sortDescending)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(request);

        var ordered = nodes.ToArray();
        Array.Sort(ordered, CreateComparison(sortField, sortDescending));
        return Pagination.Slice(ordered, request.Page, request.PageSize, ToResponse);
    }

    public static NodeResponse ToResponse(DicomNodeDetails node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return new NodeResponse(
            node.Id,
            node.Name,
            node.AeTitle,
            node.Host,
            node.Port,
            node.Role.ToString(),
            node.Enabled,
            node.UseTls);
    }

    public static ApiErrorResponse ToError(NodeOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return ApiResults.Error(
            result.ErrorCode ?? "NODE_OPERATION_FAILED",
            result.ErrorMessage ?? "The node operation failed.",
            result.Errors);
    }

    private static Comparison<DicomNodeDetails> CreateComparison(NodeSortField sortField, bool descending)
        => sortField switch
        {
            NodeSortField.Id => CreateComparison(node => node.Id, Comparer<Guid>.Default, descending),
            NodeSortField.AeTitle => CreateComparison(node => node.AeTitle, StringComparer.Ordinal, descending),
            _ => CreateComparison(node => node.Name, StringComparer.Ordinal, descending),
        };

    private static Comparison<DicomNodeDetails> CreateComparison<TKey>(
        Func<DicomNodeDetails, TKey> keySelector,
        IComparer<TKey> comparer,
        bool descending)
        => (left, right) =>
        {
            var primary = comparer.Compare(keySelector(left), keySelector(right));
            var result = primary != 0 ? primary : left.Id.CompareTo(right.Id);
            return descending ? -result : result;
        };

    public static bool TryCreateEchoRequest(
        DicomNodeDetails node,
        string callingAe,
        out DicomEchoRequest? request,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(node);

        request = null;
        var validationErrors = new List<string>();

        if (node.Role != DicomNodeRole.Remote)
        {
            validationErrors.Add("C-ECHO can only be executed against a remote node.");
        }

        if (!node.Enabled)
        {
            validationErrors.Add("The DICOM node is disabled.");
        }

        if (string.IsNullOrWhiteSpace(node.Host))
        {
            validationErrors.Add("Host is required for remote nodes.");
        }

        if (node.Port is < 1 or > 65535)
        {
            validationErrors.Add("Port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(callingAe))
        {
            validationErrors.Add("Calling AE Title must not be empty.");
        }

        if (validationErrors.Count > 0)
        {
            errors = validationErrors;
            return false;
        }

        request = new DicomEchoRequest(node.Host!, node.Port, callingAe.Trim(), node.AeTitle);
        errors = [];
        return true;
    }

    public static NodeEchoResponse ToEchoResponse(DicomNodeDetails node, DicomEchoResult result)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(result);

        return new NodeEchoResponse(
            node.Id,
            node.AeTitle,
            node.Host ?? string.Empty,
            node.Port,
            result.Success,
            result.StatusCode,
            result.ErrorCode,
            result.ErrorMessage);
    }

    private static bool TryParseRole(string? value, out DicomNodeRole role, out string error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            role = DicomNodeRole.Remote;
            error = string.Empty;
            return true;
        }

        if (Enum.TryParse<DicomNodeRole>(value.Trim(), ignoreCase: true, out role)
            && Enum.IsDefined(role))
        {
            error = string.Empty;
            return true;
        }

        role = DicomNodeRole.Remote;
        error = "Role must be Local or Remote.";
        return false;
    }
}
