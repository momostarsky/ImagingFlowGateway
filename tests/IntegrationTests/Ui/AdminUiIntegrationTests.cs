using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Ui;

/// <summary>
/// 验证 M4-T3 管理界面的 Razor Pages 渲染、RBAC、HTMX、国际化、防伪与数据库一致性。
/// </summary>
public sealed class AdminUiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly Regex RawTokenPattern = new(
        "ifg_[A-Z2-9]{8}_[0-9a-f]{64}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CsrfMetaPattern = new(
        "<meta name=\"csrf-token\" content=\"([^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public async Task AdminUi_Pages_Rbac_Htmx_StaticAssets_And_Localization_Work()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("ui-rbac");
        var (process, listenUrl) = await StartApiAsync("ui-rbac", dataRoot);
        await using var apiProcess = process;

        using var anonymous = CreateBrowserClient(listenUrl);
        var anonymousHome = await anonymous.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, anonymousHome.StatusCode);
        Assert.Contains("/login", anonymousHome.Headers.Location?.ToString(), StringComparison.Ordinal);

        using var admin = await LoginBrowserAsync(listenUrl);
        foreach (var path in new[] { "/", "/Nodes", "/Routes", "/Transfers", "/Objects", "/Storage", "/Archive", "/Logs", "/Settings" })
        {
            var response = await admin.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} returned {(int)response.StatusCode}: {html}");
            Assert.Contains("<html", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("lang=\"en\"", html, StringComparison.Ordinal);
            Assert.Matches(CsrfMetaPattern, html);
        }

        var dashboard = await (await admin.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("Dashboard", dashboard, StringComparison.Ordinal);
        Assert.Contains("/css/tailwind.css", dashboard, StringComparison.Ordinal);
        Assert.Contains("/js/htmx.min.js", dashboard, StringComparison.Ordinal);
        Assert.Contains("/js/alpine.min.js", dashboard, StringComparison.Ordinal);
        Assert.Contains("/js/admin.js", dashboard, StringComparison.Ordinal);
        Assert.DoesNotContain("cdn.", dashboard, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unpkg.com", dashboard, StringComparison.OrdinalIgnoreCase);

        foreach (var asset in new[] { "/css/tailwind.css", "/js/htmx.min.js", "/js/alpine.min.js", "/js/admin.js" })
        {
            var response = await admin.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync()), asset);
        }

        var partialResponse = await SendAsync(admin, HttpMethod.Get, "/Nodes", htmx: true);
        Assert.Equal(HttpStatusCode.OK, partialResponse.StatusCode);
        var partialHtml = await partialResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<!DOCTYPE html>", partialHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<table", partialHtml, StringComparison.Ordinal);

        var statusBar = await admin.GetAsync("/Storage?handler=StatusBar");
        Assert.Equal(HttpStatusCode.OK, statusBar.StatusCode);
        var statusBarHtml = await statusBar.Content.ReadAsStringAsync();
        Assert.Contains("stor", statusBarHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<html", statusBarHtml, StringComparison.OrdinalIgnoreCase);

        var csrf = await GetCsrfTokenAsync(admin);
        var languageResponse = await PostFormAsync(
            admin,
            "/Language",
            new Dictionary<string, string>
            {
                ["culture"] = "es",
                ["returnUrl"] = "/",
            },
            csrf);
        Assert.Equal(HttpStatusCode.Redirect, languageResponse.StatusCode);
        Assert.Contains(
            "es",
            string.Join(";", languageResponse.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : []),
            StringComparison.Ordinal);
        var spanishDashboard = await (await admin.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("lang=\"es\"", spanishDashboard, StringComparison.Ordinal);
        Assert.Contains("Panel", spanishDashboard, StringComparison.Ordinal);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var operatorName = $"uiop{suffix}";
        var readonlyName = $"uiro{suffix}";
        var auditorName = $"uiau{suffix}";
        var password = "UiPass!2026Secure";
        foreach (var (name, role) in new[]
                 {
                     (operatorName, GatewayRoles.Operator),
                     (readonlyName, GatewayRoles.ReadOnly),
                     (auditorName, GatewayRoles.Auditor),
                 })
        {
            var createUser = await PostFormAsync(
                admin,
                "/Settings?handler=CreateUser",
                new Dictionary<string, string>
                {
                    ["newUserName"] = name,
                    ["newPassword"] = password,
                    ["newRole"] = role,
                    ["newMustChangePassword"] = "true",
                },
                csrf);
            Assert.True(createUser.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);
        }

        await using (var context = CreateContext())
        {
            Assert.Equal(GatewayRoles.Operator, (await context.AppUsers.SingleAsync(user => user.UserName == operatorName)).Role);
            Assert.Equal(GatewayRoles.ReadOnly, (await context.AppUsers.SingleAsync(user => user.UserName == readonlyName)).Role);
            Assert.Equal(GatewayRoles.Auditor, (await context.AppUsers.SingleAsync(user => user.UserName == auditorName)).Role);
        }

        using var @operator = await LoginBrowserAsync(listenUrl, operatorName, password);
        var operatorNodes = await @operator.GetAsync("/Nodes");
        Assert.Equal(HttpStatusCode.OK, operatorNodes.StatusCode);
        var operatorNodesHtml = await operatorNodes.Content.ReadAsStringAsync();
        Assert.Contains("handler=Create", operatorNodesHtml, StringComparison.OrdinalIgnoreCase);
        var operatorArchive = await @operator.GetAsync("/Archive");
        Assert.Equal(HttpStatusCode.OK, operatorArchive.StatusCode);
        var operatorArchiveHtml = await operatorArchive.Content.ReadAsStringAsync();
        Assert.Contains("handler=Restore", operatorArchiveHtml, StringComparison.Ordinal);

        var operatorCsrf = await GetCsrfTokenAsync(@operator);
        var invalidOperatorRestore = await PostFormAsync(
            @operator,
            "/Archive?handler=Restore",
            new Dictionary<string, string>
            {
                ["studyInstanceUid"] = "not-a-uid",
            },
            operatorCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, invalidOperatorRestore.StatusCode);

        var nodeName = $"UIOperatorNode{suffix}";
        var createNode = await PostFormAsync(
            @operator,
            "/Nodes?handler=Create",
            new Dictionary<string, string>
            {
                ["nodeName"] = nodeName,
                ["nodeAeTitle"] = $"AE{suffix}"[..8],
                ["nodeHost"] = "127.0.0.1",
                ["nodePort"] = "11112",
                ["nodeRole"] = "Remote",
                ["nodeEnabled"] = "true",
            },
            operatorCsrf);
        Assert.True(
            createNode.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther,
            $"Operator create node returned {(int)createNode.StatusCode}: {await createNode.Content.ReadAsStringAsync()}\nHost output:\n{apiProcess.Output}");
        Assert.Equal(HttpStatusCode.Forbidden, (await @operator.GetAsync("/Settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await @operator.GetAsync("/Logs")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                @operator,
                "/Settings?handler=CreateUser",
                new Dictionary<string, string>
                {
                    ["newUserName"] = $"blocked{suffix}",
                    ["newPassword"] = password,
                    ["newRole"] = GatewayRoles.Admin,
                },
                operatorCsrf)).StatusCode);

        await using (var context = CreateContext())
        {
            var node = await context.DicomNodes.SingleAsync(item => item.Name == nodeName);
            Assert.Equal(DicomNodeRole.Remote, node.Role);
            Assert.True(node.Enabled);
        }

        using var reader = await LoginBrowserAsync(listenUrl, readonlyName, password);
        var readerNodes = await reader.GetAsync("/Nodes");
        Assert.Equal(HttpStatusCode.OK, readerNodes.StatusCode);
        Assert.DoesNotContain(
            "handler=Create",
            await readerNodes.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/Storage")).StatusCode);
        var readerArchive = await reader.GetAsync("/Archive");
        Assert.Equal(HttpStatusCode.OK, readerArchive.StatusCode);
        var readerArchiveHtml = await readerArchive.Content.ReadAsStringAsync();
        Assert.DoesNotContain("handler=Restore", readerArchiveHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("handler=Retry", readerArchiveHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Restore by Study / Series", readerArchiveHtml, StringComparison.Ordinal);
        var readerCsrf = await GetCsrfTokenAsync(reader);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                reader,
                "/Archive?handler=Restore",
                new Dictionary<string, string> { ["studyInstanceUid"] = "1.2.826.0.1.3680043.8.498.1" },
                readerCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                reader,
                "/Archive?handler=Retry",
                new Dictionary<string, string> { ["jobId"] = Guid.NewGuid().ToString() },
                readerCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                reader,
                "/Nodes?handler=Create",
                new Dictionary<string, string>
                {
                    ["nodeName"] = $"readonly{suffix}",
                    ["nodeAeTitle"] = "READONLY",
                    ["nodeHost"] = "127.0.0.1",
                    ["nodePort"] = "11113",
                    ["nodeRole"] = "Remote",
                    ["nodeEnabled"] = "true",
                },
                readerCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                reader,
                "/Storage?handler=UpdatePolicy",
                new Dictionary<string, string>
                {
                    ["retentionDays"] = "30",
                    ["syncWindowStart"] = "01:00",
                    ["syncWindowEnd"] = "05:00",
                },
                readerCsrf)).StatusCode);

        using var auditor = await LoginBrowserAsync(listenUrl, auditorName, password);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/Logs")).StatusCode);
        var auditorNodes = await auditor.GetAsync("/Nodes");
        Assert.Equal(HttpStatusCode.OK, auditorNodes.StatusCode);
        Assert.DoesNotContain(
            "handler=Create",
            await auditorNodes.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync("/Settings")).StatusCode);
        var auditorCsrf = await GetCsrfTokenAsync(auditor);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostFormAsync(
                auditor,
                "/Nodes?handler=Create",
                new Dictionary<string, string>
                {
                    ["nodeName"] = $"auditor{suffix}",
                    ["nodeAeTitle"] = "AUDITOR",
                    ["nodeHost"] = "127.0.0.1",
                    ["nodePort"] = "11114",
                    ["nodeRole"] = "Remote",
                    ["nodeEnabled"] = "true",
                },
                auditorCsrf)).StatusCode);

        var logout = await PostFormAsync(
            auditor,
            "/Logout",
            Array.Empty<KeyValuePair<string, string>>(),
            auditorCsrf);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal("/login", logout.Headers.Location?.OriginalString);
        await using (var context = CreateContext())
        {
            Assert.True(
                await context.AuditEvents.AnyAsync(
                    item => item.Action == AuthAuditActions.Logout && item.Actor == auditorName));
        }
        Assert.Equal(HttpStatusCode.Redirect, (await auditor.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task AdminUi_Forms_EnforceCsrf_EscapeInput_And_PersistToDatabase()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("ui-forms");
        var (process, listenUrl) = await StartApiAsync("ui-forms", dataRoot);
        await using var apiProcess = process;

        using var admin = await LoginBrowserAsync(listenUrl);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var missingCsrf = await PostFormAsync(
            admin,
            "/Nodes?handler=Create",
            new Dictionary<string, string>
            {
                ["nodeName"] = $"NoCsrf{suffix}",
                ["nodeAeTitle"] = "NOCSRF",
                ["nodeHost"] = "127.0.0.1",
                ["nodePort"] = "11115",
                ["nodeRole"] = "Remote",
                ["nodeEnabled"] = "true",
            },
            csrfToken: null);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);

        var xssQuery = Uri.EscapeDataString("<script>alert(1)</script>");
        var xssResponse = await admin.GetAsync($"/Nodes?q={xssQuery}");
        Assert.Equal(HttpStatusCode.OK, xssResponse.StatusCode);
        var xssHtml = await xssResponse.Content.ReadAsStringAsync();
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", xssHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", xssHtml, StringComparison.Ordinal);

        var csrf = await GetCsrfTokenAsync(admin);
        var nodeName = $"UiNode{suffix}";
        var createNode = await PostFormAsync(
            admin,
            "/Nodes?handler=Create",
            new Dictionary<string, string>
            {
                ["nodeName"] = nodeName,
                ["nodeAeTitle"] = "UINODE",
                ["nodeHost"] = "127.0.0.1",
                ["nodePort"] = "11116",
                ["nodeRole"] = "Remote",
                ["nodeEnabled"] = "true",
            },
            csrf);
        Assert.True(createNode.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);

        Guid nodeId;
        await using (var context = CreateContext())
        {
            nodeId = (await context.DicomNodes.SingleAsync(item => item.Name == nodeName)).Id;
        }

        var createRoute = await PostFormAsync(
            admin,
            "/Routes?handler=Create",
            [
                new KeyValuePair<string, string>("routePriority", "5"),
                new KeyValuePair<string, string>("routeConditions", "{\"modality\":\"CT\"}"),
                new KeyValuePair<string, string>("destinationIds", nodeId.ToString()),
                new KeyValuePair<string, string>("routeEnabled", "true"),
            ],
            csrf);
        Assert.True(createRoute.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);
        await using (var context = CreateContext())
        {
            var rule = await context.RouteRules.SingleAsync(item => item.Priority == 5 && item.DestinationIds.Contains(nodeId));
            Assert.True(rule.Enabled);
        }

        var updatePolicy = await PostFormAsync(
            admin,
            "/Storage?handler=UpdatePolicy",
            new Dictionary<string, string>
            {
                ["retentionDays"] = "30",
                ["syncWindowStart"] = "01:00",
                ["syncWindowEnd"] = "05:00",
                ["cleanupEnabled"] = "true",
                ["allowCleanupWithoutArchive"] = "false",
                ["confirmHighRisk"] = "false",
            },
            csrf);
        Assert.True(updatePolicy.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);
        await using (var context = CreateContext())
        {
            var policy = await context.StoragePolicies.SingleAsync();
            Assert.Equal(30, policy.RetentionDays);
            Assert.Equal(new TimeOnly(1, 0), policy.SyncWindowStart);
            Assert.Equal(new TimeOnly(5, 0), policy.SyncWindowEnd);
            Assert.True(policy.CleanupEnabled);
            Assert.False(policy.AllowCleanupWithoutArchive);
        }

        var tokenName = $"UiToken{suffix}";
        var createToken = await PostFormAsync(
            admin,
            "/Settings?handler=CreateToken",
            new Dictionary<string, string>
            {
                ["tokenName"] = tokenName,
                ["tokenRole"] = GatewayRoles.Operator,
            },
            csrf);
        Assert.Equal(HttpStatusCode.OK, createToken.StatusCode);
        var tokenHtml = await createToken.Content.ReadAsStringAsync();
        var rawMatch = RawTokenPattern.Match(tokenHtml);
        Assert.True(rawMatch.Success);
        var rawToken = rawMatch.Value;
        var tokenPrefix = rawToken.Split('_')[1];

        Guid tokenId;
        await using (var context = CreateContext())
        {
            var token = await context.ApiTokens.SingleAsync(item => item.Name == tokenName);
            tokenId = token.Id;
            Assert.Equal(tokenPrefix, token.Prefix);
            Assert.False(string.IsNullOrWhiteSpace(token.Salt));
            Assert.DoesNotContain(rawToken, token.TokenHash, StringComparison.Ordinal);
            Assert.DoesNotContain(rawToken.Split('_')[2], token.TokenHash, StringComparison.Ordinal);
        }

        var settingsAgain = await (await admin.GetAsync("/Settings")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(rawToken, settingsAgain, StringComparison.Ordinal);

        var revokeToken = await PostFormAsync(
            admin,
            "/Settings?handler=RevokeToken",
            new Dictionary<string, string> { ["id"] = tokenId.ToString() },
            csrf);
        Assert.True(revokeToken.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);
        await using (var context = CreateContext())
        {
            var token = await context.ApiTokens.SingleAsync(item => item.Id == tokenId);
            Assert.True(token.IsRevoked);
            Assert.NotNull(token.RevokedAt);
        }

        var objectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = $"1.2.826.0.1.3680043.8.498.1.{suffix}",
                SopClassUid = "1.2.840.10008.5.1.4.1.1.2",
                StudyUid = $"1.2.826.0.1.3680043.8.498.2.{suffix}",
                SeriesUid = $"1.2.826.0.1.3680043.8.498.3.{suffix}",
                Modality = "CT",
                FilePath = Path.Combine(dataRoot, "spool", "ui-test.dcm"),
                Size = 2048,
                Checksum = new string('a', 64),
                SourceAeTitle = "UI_SCU",
                ReceivedAt = DateTimeOffset.UtcNow,
                RoutingStatus = RoutingStatus.Routed,
                RouteRuleId = null,
            });
            context.TransferJobs.Add(new TransferJob
            {
                Id = jobId,
                ObjectId = objectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Pending,
                Attempts = 0,
                StatusChangedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        var detailResponse = await admin.GetAsync($"/Transfers?id={jobId}");
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        var detailHtml = await detailResponse.Content.ReadAsStringAsync();
        Assert.Contains(jobId.ToString(), detailHtml, StringComparison.OrdinalIgnoreCase);

        var cancelResponse = await PostFormAsync(
            admin,
            "/Transfers?handler=Operate",
            new Dictionary<string, string>
            {
                ["id"] = jobId.ToString(),
                ["action"] = "Cancel",
            },
            csrf,
            htmx: true);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        Assert.DoesNotContain(
            "<!DOCTYPE html>",
            await cancelResponse.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);

        await using (var context = CreateContext())
        {
            var job = await context.TransferJobs.SingleAsync(item => item.Id == jobId);
            Assert.Equal(TransferJobStatus.Cancelled, job.Status);
        }
    }

    private async Task<(BackgroundProcess Process, string ListenUrl)> StartApiAsync(
        string instanceName,
        string dataRoot)
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = instanceName,
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);

        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.Combine(ProcessHelpers.FindRepoRoot(), "src", "ImagingFlow.Gateway.ApiHost"),
            environment);
        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        }
        catch
        {
            var output = process.Output;
            await process.KillAsync();
            await process.DisposeAsync();
            throw new InvalidOperationException($"API host failed to start. Output:\n{output}");
        }

        return (process, listenUrl);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static HttpClient CreateBrowserClient(string listenUrl)
    {
        var cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
            AllowAutoRedirect = false,
            UseCookies = true,
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(listenUrl),
        };
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return client;
    }

    private static async Task<HttpClient> LoginBrowserAsync(
        string listenUrl,
        string userName = AuthIntegrationHelper.AdminUserName,
        string password = AuthIntegrationHelper.AdminPassword)
    {
        var client = CreateBrowserClient(listenUrl);
        try
        {
            var response = await client.PostAsync(
                "/login",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["username"] = userName,
                    ["password"] = password,
                }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<string> GetCsrfTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var match = CsrfMetaPattern.Match(await response.Content.ReadAsStringAsync());
        Assert.True(match.Success);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string path,
        IEnumerable<KeyValuePair<string, string>> fields,
        string? csrfToken,
        bool htmx = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields),
        };
        if (csrfToken is not null)
        {
            request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrfToken);
        }

        if (htmx)
        {
            request.Headers.TryAddWithoutValidation("HX-Request", "true");
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        bool htmx = false)
    {
        var request = new HttpRequestMessage(method, path);
        if (htmx)
        {
            request.Headers.TryAddWithoutValidation("HX-Request", "true");
        }

        return await client.SendAsync(request);
    }
}
