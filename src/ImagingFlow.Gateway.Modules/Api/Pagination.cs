using System.Globalization;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 统一管理 API 列表分页参数与响应契约。
/// </summary>
public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int Total);

/// <summary>
/// 解析后的分页请求参数。
/// </summary>
public sealed record PageRequest(int Page, int PageSize)
{
    /// <summary>分页偏移量。</summary>
    public int Offset => checked((Page - 1) * PageSize);
}

/// <summary>
/// 统一分页与排序参数解析助手。
/// </summary>
public static class Pagination
{
    /// <summary>默认页码。</summary>
    public const int DefaultPage = 1;

    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 50;

    /// <summary>每页最大条数。</summary>
    public const int MaxPageSize = 200;

    /// <summary>
    /// 解析 page 与 pageSize 查询参数，非法参数追加到 <paramref name="errors"/>。
    /// </summary>
    public static bool TryParse(
        string? page,
        string? pageSize,
        List<string> errors,
        out int parsedPage,
        out int parsedPageSize)
    {
        ArgumentNullException.ThrowIfNull(errors);

        var valid = true;
        parsedPage = DefaultPage;
        parsedPageSize = DefaultPageSize;

        if (!string.IsNullOrWhiteSpace(page))
        {
            if (!int.TryParse(
                page.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var pageValue))
            {
                errors.Add("page must be an integer.");
                valid = false;
            }
            else if (pageValue < 1)
            {
                errors.Add("page must be greater than or equal to 1.");
                valid = false;
            }
            else
            {
                parsedPage = pageValue;
            }
        }

        if (!string.IsNullOrWhiteSpace(pageSize))
        {
            if (!int.TryParse(
                pageSize.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var pageSizeValue))
            {
                errors.Add("pageSize must be an integer.");
                valid = false;
            }
            else if (pageSizeValue is < 1 or > MaxPageSize)
            {
                errors.Add($"pageSize must be between 1 and {MaxPageSize}.");
                valid = false;
            }
            else
            {
                parsedPageSize = pageSizeValue;
            }
        }

        if (valid && (long)(parsedPage - 1) * parsedPageSize > int.MaxValue)
        {
            errors.Add("page is too large for the requested pageSize.");
            valid = false;
        }

        return valid;
    }

    /// <summary>
    /// 解析 sort 查询参数，格式为 <c>field</c> 或 <c>field:asc|desc</c>。
    /// </summary>
    public static bool TryParseSort<TField>(
        string? sort,
        TField defaultField,
        bool defaultDescending,
        out TField field,
        out bool descending,
        out string? error)
        where TField : struct, Enum
    {
        field = defaultField;
        descending = defaultDescending;
        error = null;

        if (string.IsNullOrWhiteSpace(sort))
        {
            return true;
        }

        var parts = sort.Trim().Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || parts[0].Length == 0)
        {
            error = "sort must be in the form 'field[:asc|desc]'.";
            return false;
        }

        var matched = false;
        foreach (var name in Enum.GetNames<TField>())
        {
            if (string.Equals(name, parts[0], StringComparison.OrdinalIgnoreCase))
            {
                field = Enum.Parse<TField>(name);
                matched = true;
                break;
            }
        }

        if (!matched)
        {
            error = $"sort field '{parts[0]}' is not supported. Supported fields: {string.Join(", ", Enum.GetNames<TField>())}.";
            return false;
        }

        if (parts.Length == 2)
        {
            if (string.Equals(parts[1], "asc", StringComparison.OrdinalIgnoreCase))
            {
                descending = false;
            }
            else if (string.Equals(parts[1], "desc", StringComparison.OrdinalIgnoreCase))
            {
                descending = true;
            }
            else
            {
                error = "sort direction must be 'asc' or 'desc'.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 对已排序的内存列表分页并映射为响应。
    /// </summary>
    public static PagedResponse<TResponse> Slice<T, TResponse>(
        IReadOnlyList<T> ordered,
        int page,
        int pageSize,
        Func<T, TResponse> selector)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(selector);

        var offset = (long)(page - 1) * pageSize;
        var items = offset >= ordered.Count
            ? Array.Empty<TResponse>()
            : ordered
                .Skip((int)offset)
                .Take(pageSize)
                .Select(selector)
                .ToArray();

        return new PagedResponse<TResponse>(items, page, pageSize, ordered.Count);
    }
}
