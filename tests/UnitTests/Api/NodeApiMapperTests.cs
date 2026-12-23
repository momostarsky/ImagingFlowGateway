using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class NodeApiMapperTests
{
    [Fact]
    public void TryMapCreate_MapsValidRequest_WithDefaults()
    {
        var request = new NodeWriteRequest("PACS", "PACS_AE", "pacs.example.test", 11112, null, null);

        var mapped = NodeApiMapper.TryMapCreate(request, out var registration, out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.NotNull(registration);
        Assert.Equal("PACS", registration!.Name);
        Assert.Equal("PACS_AE", registration.AeTitle);
        Assert.Equal("pacs.example.test", registration.Host);
        Assert.Equal(11112, registration.Port);
        Assert.Equal(DicomNodeRole.Remote, registration.Role);
        Assert.True(registration.Enabled);
    }

    [Fact]
    public void TryMapCreate_MapsRoleCaseInsensitively_AndEnabledFalse()
    {
        var request = new NodeWriteRequest("Local", "IMAGINGFLOW", null, 11112, "local", false);

        var mapped = NodeApiMapper.TryMapCreate(request, out var registration, out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.Equal(DicomNodeRole.Local, registration!.Role);
        Assert.False(registration.Enabled);
    }

    [Fact]
    public void TryMapCreate_MapsUseTls()
    {
        var request = new NodeWriteRequest("PACS", "PACS_AE", "pacs.example.test", 11112, "Remote", true, UseTls: true);

        Assert.True(NodeApiMapper.TryMapCreate(request, out var registration, out _));

        Assert.True(registration!.UseTls);
        Assert.True(NodeApiMapper.TryMapUpdate(request, out var update, out _));
        Assert.True(update!.UseTls);
    }

    [Fact]
    public void TryMapCreate_RejectsNullRequest()
    {
        var mapped = NodeApiMapper.TryMapCreate(null, out var registration, out var errors);

        Assert.False(mapped);
        Assert.Null(registration);
        Assert.Single(errors);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("99")]
    public void TryMapCreate_RejectsInvalidRole(string role)
    {
        var request = new NodeWriteRequest("PACS", "PACS_AE", "pacs.example.test", 11112, role, true);

        var mapped = NodeApiMapper.TryMapCreate(request, out var registration, out var errors);

        Assert.False(mapped);
        Assert.Null(registration);
        Assert.Contains(errors, error => error.Contains("Role", StringComparison.Ordinal));
    }

    [Fact]
    public void TryMapCreate_RejectsUndefinedNumericRole()
    {
        var request = new NodeWriteRequest("PACS", "PACS_AE", "pacs.example.test", 11112, "42", true);

        var mapped = NodeApiMapper.TryMapCreate(request, out _, out var errors);

        Assert.False(mapped);
        Assert.Contains(errors, error => error.Contains("Role", StringComparison.Ordinal));
    }

    [Fact]
    public void TryMapCreate_UsesEmptyStrings_ForNullNameAndAeTitle()
    {
        var request = new NodeWriteRequest(null, null, null, 11112, "Remote", true);

        var mapped = NodeApiMapper.TryMapCreate(request, out var registration, out _);

        Assert.True(mapped);
        Assert.Equal(string.Empty, registration!.Name);
        Assert.Equal(string.Empty, registration.AeTitle);
    }

    [Fact]
    public void TryMapUpdate_MapsValidRequest()
    {
        var request = new NodeWriteRequest("Updated", "UPDATED_AE", "10.0.0.1", 104, "Remote", false);

        var mapped = NodeApiMapper.TryMapUpdate(request, out var update, out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.NotNull(update);
        Assert.Equal("Updated", update!.Name);
        Assert.Equal("UPDATED_AE", update.AeTitle);
        Assert.Equal("10.0.0.1", update.Host);
        Assert.Equal(104, update.Port);
        Assert.Equal(DicomNodeRole.Remote, update.Role);
        Assert.False(update.Enabled);
    }

    [Fact]
    public void TryMapUpdate_RejectsNullRequest()
    {
        var mapped = NodeApiMapper.TryMapUpdate(null, out var update, out var errors);

        Assert.False(mapped);
        Assert.Null(update);
        Assert.Single(errors);
    }

    [Fact]
    public void TryMapUpdate_RejectsInvalidRole()
    {
        var request = new NodeWriteRequest("Updated", "UPDATED_AE", "10.0.0.1", 104, "Bogus", true);

        var mapped = NodeApiMapper.TryMapUpdate(request, out var update, out var errors);

        Assert.False(mapped);
        Assert.Null(update);
        Assert.Contains(errors, error => error.Contains("Role", StringComparison.Ordinal));
    }

    [Fact]
    public void ToResponse_MapsAllFields_WithRoleName()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "PACS",
            "PACS_AE",
            "pacs.example.test",
            11112,
            DicomNodeRole.Local,
            false,
            UseTls: true);

        var response = NodeApiMapper.ToResponse(node);

        Assert.Equal(node.Id, response.Id);
        Assert.Equal("PACS", response.Name);
        Assert.Equal("PACS_AE", response.AeTitle);
        Assert.Equal("pacs.example.test", response.Host);
        Assert.Equal(11112, response.Port);
        Assert.Equal("Local", response.Role);
        Assert.False(response.Enabled);
        Assert.True(response.UseTls);
    }

    [Fact]
    public void ToResponse_Throws_ForNullNode()
    {
        Assert.Throws<ArgumentNullException>(() => NodeApiMapper.ToResponse(null!));
    }

    [Fact]
    public void ToError_MapsOperationResult()
    {
        var result = NodeOperationResult.Conflict("DUPLICATE_AE_TITLE", "Duplicate AE title.");

        var error = NodeApiMapper.ToError(result);

        Assert.Equal("DUPLICATE_AE_TITLE", error.Code);
        Assert.Equal("Duplicate AE title.", error.Message);
        Assert.Empty(error.Details);
    }

    [Fact]
    public void ToError_UsesFallbacks_WhenResultHasNoDetails()
    {
        var result = new NodeOperationResult(NodeOperationStatus.NotFound, null, null, null, []);

        var error = NodeApiMapper.ToError(result);

        Assert.Equal("NODE_OPERATION_FAILED", error.Code);
        Assert.Equal("The node operation failed.", error.Message);
    }

    [Fact]
    public void ToError_Throws_ForNullResult()
    {
        Assert.Throws<ArgumentNullException>(() => NodeApiMapper.ToError(null!));
    }

    [Fact]
    public void TryParseListQuery_AppliesDefaults()
    {
        var valid = NodeApiMapper.TryParseListQuery(
            null,
            null,
            null,
            out var request,
            out var sortField,
            out var sortDescending,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(new PageRequest(1, Pagination.DefaultPageSize), request);
        Assert.Equal(NodeSortField.Name, sortField);
        Assert.False(sortDescending);
    }

    [Fact]
    public void TryParseListQuery_ParsesPageSizeAndSort()
    {
        var valid = NodeApiMapper.TryParseListQuery(
            "2",
            "10",
            "aeTitle:desc",
            out var request,
            out var sortField,
            out var sortDescending,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(2, request!.Page);
        Assert.Equal(10, request.PageSize);
        Assert.Equal(NodeSortField.AeTitle, sortField);
        Assert.True(sortDescending);
    }

    [Fact]
    public void TryParseListQuery_ReportsInvalidParameters()
    {
        var valid = NodeApiMapper.TryParseListQuery(
            "0",
            "201",
            "unknown",
            out var request,
            out _,
            out _,
            out var errors);

        Assert.False(valid);
        Assert.Null(request);
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void ToPagedResponse_SortsAndPagesNodes()
    {
        var nodes = new[]
        {
            new DicomNodeDetails(Guid.NewGuid(), "B Node", "B_AE", "b.example.test", 104, DicomNodeRole.Remote, true),
            new DicomNodeDetails(Guid.NewGuid(), "A Node", "C_AE", "a.example.test", 104, DicomNodeRole.Remote, true),
            new DicomNodeDetails(Guid.NewGuid(), "C Node", "A_AE", "c.example.test", 104, DicomNodeRole.Remote, false),
        };

        var response = NodeApiMapper.ToPagedResponse(
            nodes,
            new PageRequest(1, 2),
            NodeSortField.Name,
            sortDescending: false);

        Assert.Equal(3, response.Total);
        Assert.Equal(1, response.Page);
        Assert.Equal(2, response.PageSize);
        Assert.Equal(["A Node", "B Node"], response.Items.Select(node => node.Name));
    }

    [Fact]
    public void ToPagedResponse_SupportsDescendingIdSort()
    {
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var nodes = new[]
        {
            new DicomNodeDetails(first, "First", "FIRST", null, 104, DicomNodeRole.Local, true),
            new DicomNodeDetails(second, "Second", "SECOND", null, 104, DicomNodeRole.Local, true),
        };

        var response = NodeApiMapper.ToPagedResponse(
            nodes,
            new PageRequest(1, 50),
            NodeSortField.Id,
            sortDescending: true);

        Assert.Equal([second, first], response.Items.Select(node => node.Id));
    }

    [Fact]
    public void TryCreateEchoRequest_MapsRemoteEnabledNode()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "PACS",
            "PACS_AE",
            "pacs.example.test",
            104,
            DicomNodeRole.Remote,
            true);

        var mapped = NodeApiMapper.TryCreateEchoRequest(node, " IMAGINGFLOW ", out var request, out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.NotNull(request);
        Assert.Equal("pacs.example.test", request!.Host);
        Assert.Equal(104, request.Port);
        Assert.Equal("IMAGINGFLOW", request.CallingAe);
        Assert.Equal("PACS_AE", request.CalledAe);
    }

    [Fact]
    public void TryCreateEchoRequest_RejectsLocalNode()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "Local",
            "IMAGINGFLOW",
            null,
            11112,
            DicomNodeRole.Local,
            true);

        var mapped = NodeApiMapper.TryCreateEchoRequest(node, "IMAGINGFLOW", out var request, out var errors);

        Assert.False(mapped);
        Assert.Null(request);
        Assert.Contains(errors, error => error.Contains("remote node", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Host", StringComparison.Ordinal));
    }

    [Fact]
    public void TryCreateEchoRequest_RejectsDisabledNodeAndInvalidFields()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "PACS",
            "PACS_AE",
            " ",
            70000,
            DicomNodeRole.Remote,
            false);

        var mapped = NodeApiMapper.TryCreateEchoRequest(node, " ", out var request, out var errors);

        Assert.False(mapped);
        Assert.Null(request);
        Assert.Contains(errors, error => error.Contains("disabled", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Host", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("Port", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("Calling AE Title", StringComparison.Ordinal));
    }

    [Fact]
    public void TryCreateEchoRequest_ThrowsForNullNode()
    {
        Assert.Throws<ArgumentNullException>(
            () => NodeApiMapper.TryCreateEchoRequest(null!, "IMAGINGFLOW", out _, out _));
    }

    [Fact]
    public void ToEchoResponse_MapsSuccessResult()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "PACS",
            "PACS_AE",
            "pacs.example.test",
            104,
            DicomNodeRole.Remote,
            true);

        var response = NodeApiMapper.ToEchoResponse(node, DicomEchoResult.Succeeded(0x0000));

        Assert.Equal(node.Id, response.NodeId);
        Assert.Equal("PACS_AE", response.AeTitle);
        Assert.Equal("pacs.example.test", response.Host);
        Assert.Equal(104, response.Port);
        Assert.True(response.Success);
        Assert.Equal((ushort)0x0000, response.StatusCode);
        Assert.Null(response.ErrorCode);
        Assert.Null(response.ErrorMessage);
    }

    [Fact]
    public void ToEchoResponse_MapsFailureResult_AndNullHost()
    {
        var node = new DicomNodeDetails(
            Guid.NewGuid(),
            "PACS",
            "PACS_AE",
            null,
            104,
            DicomNodeRole.Remote,
            true);

        var response = NodeApiMapper.ToEchoResponse(
            node,
            DicomEchoResult.Failed(false, "C_ECHO_0110", "Processing failure", 0x0110));

        Assert.False(response.Success);
        Assert.Equal(string.Empty, response.Host);
        Assert.Equal("C_ECHO_0110", response.ErrorCode);
        Assert.Equal("Processing failure", response.ErrorMessage);
        Assert.Equal((ushort)0x0110, response.StatusCode);
    }

    [Fact]
    public void ToEchoResponse_ThrowsForNullArguments()
    {
        var node = new DicomNodeDetails(Guid.NewGuid(), "PACS", "PACS_AE", "host", 104, DicomNodeRole.Remote, true);

        Assert.Throws<ArgumentNullException>(() => NodeApiMapper.ToEchoResponse(null!, DicomEchoResult.Succeeded(0)));
        Assert.Throws<ArgumentNullException>(() => NodeApiMapper.ToEchoResponse(node, null!));
    }
}
