using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M4-T1 认证、角色权限与审计（SEC-001~003）的端到端行为。
/// </summary>
public sealed class AuthApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly Regex RawTokenPattern = new(
        "^ifg_[A-Z2-9]{8}_[0-9a-f]{64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public async Task AuthenticationSessionAndRbac_AreEnforcedAndAudited()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("auth-rbac");
        var (process, listenUrl) = await StartApiAsync("auth-rbac", dataRoot);
        await using var apiProcess = process;

        using var anonymous = new HttpClient { BaseAddress = new Uri(listenUrl) };

        var anonymousNodes = await anonymous.GetAsync("/api/v1/nodes");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousNodes.StatusCode);
        var anonymousRoutes = await anonymous.PostAsJsonAsync("/api/v1/routes", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRoutes.StatusCode);
        var anonymousUsers = await anonymous.GetAsync("/api/v1/auth/users");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousUsers.StatusCode);
        var anonymousMe = await anonymous.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousMe.StatusCode);

        var loginPage = await anonymous.GetAsync("/login");
        Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
        Assert.Equal("text/html", loginPage.Content.Headers.ContentType?.MediaType);
        var loginHtml = await loginPage.Content.ReadAsStringAsync();
        Assert.Contains("ImagingFlow Gateway 登录", loginHtml, StringComparison.Ordinal);
        Assert.Contains("action=\"/login\"", loginHtml, StringComparison.Ordinal);

        var (failedStatus, failedBody) = await AttemptLoginAsync(
            listenUrl,
            AuthIntegrationHelper.AdminUserName,
            "WrongPassword!123");
        Assert.Equal(HttpStatusCode.Unauthorized, failedStatus);
        Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, failedBody, StringComparison.Ordinal);

        var (adminClient, setCookies) = await LoginForCookieAssertionAsync(listenUrl);
        using var admin = adminClient;
        var setCookie = Assert.Single(setCookies);
        Assert.Contains("imagingflow.session=", setCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);

        var adminMe = await admin.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal("admin", adminMe.GetProperty("userName").GetString());
        Assert.Equal("admin", adminMe.GetProperty("role").GetString());
        Assert.Equal("Cookies", adminMe.GetProperty("authenticationMethod").GetString());
        Assert.True(adminMe.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(JsonValueKind.Null, adminMe.GetProperty("tokenId").ValueKind);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/nodes")).StatusCode);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var operatorName = $"operator-{suffix}";
        var readerName = $"reader-{suffix}";
        var auditorName = $"auditor-{suffix}";
        const string operatorPassword = "Operator!Pass123";
        const string readerPassword = "Reader!Pass123";
        const string auditorPassword = "Auditor!Pass123";

        var createOperator = await admin.PostAsJsonAsync(
            "/api/v1/auth/users",
            new { userName = operatorName, password = operatorPassword, role = "operator", mustChangePassword = false });
        Assert.Equal(HttpStatusCode.Created, createOperator.StatusCode);
        var createdOperatorJson = await createOperator.Content.ReadAsStringAsync();
        Assert.DoesNotContain(operatorPassword, createdOperatorJson, StringComparison.Ordinal);
        Assert.DoesNotContain("passwordHash", createdOperatorJson, StringComparison.OrdinalIgnoreCase);
        using (var createdOperator = JsonDocument.Parse(createdOperatorJson))
        {
            Assert.Equal(operatorName, createdOperator.RootElement.GetProperty("userName").GetString());
            Assert.Equal("operator", createdOperator.RootElement.GetProperty("role").GetString());
            Assert.True(createdOperator.RootElement.GetProperty("enabled").GetBoolean());
            Assert.False(createdOperator.RootElement.GetProperty("mustChangePassword").GetBoolean());
        }

        var duplicateUser = await admin.PostAsJsonAsync(
            "/api/v1/auth/users",
            new { userName = operatorName, password = operatorPassword, role = "operator", mustChangePassword = false });
        Assert.Equal(HttpStatusCode.Conflict, duplicateUser.StatusCode);
        Assert.Contains(
            "AUTH_USER_EXISTS",
            await duplicateUser.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var invalidRole = await admin.PostAsJsonAsync(
            "/api/v1/auth/users",
            new { userName = $"invalid-{suffix}", password = operatorPassword, role = "superuser" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidRole.StatusCode);
        Assert.Contains(
            "AUTH_VALIDATION_FAILED",
            await invalidRole.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var weakPassword = await admin.PostAsJsonAsync(
            "/api/v1/auth/users",
            new { userName = $"weak-{suffix}", password = "short", role = "readonly" });
        Assert.Equal(HttpStatusCode.BadRequest, weakPassword.StatusCode);
        Assert.Contains(
            "AUTH_VALIDATION_FAILED",
            await weakPassword.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        Assert.Equal(
            HttpStatusCode.Created,
            (await admin.PostAsJsonAsync(
                "/api/v1/auth/users",
                new { userName = readerName, password = readerPassword, role = "readonly", mustChangePassword = false })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Created,
            (await admin.PostAsJsonAsync(
                "/api/v1/auth/users",
                new { userName = auditorName, password = auditorPassword, role = "auditor", mustChangePassword = true })).StatusCode);

        var userListResponse = await admin.GetAsync("/api/v1/auth/users");
        Assert.Equal(HttpStatusCode.OK, userListResponse.StatusCode);
        var userListJson = await userListResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain(operatorPassword, userListJson, StringComparison.Ordinal);
        Assert.DoesNotContain(readerPassword, userListJson, StringComparison.Ordinal);
        Assert.DoesNotContain(auditorPassword, userListJson, StringComparison.Ordinal);
        Assert.DoesNotContain("passwordHash", userListJson, StringComparison.OrdinalIgnoreCase);
        using (var usersDocument = JsonDocument.Parse(userListJson))
        {
            Assert.Equal(1, usersDocument.RootElement.GetProperty("page").GetInt32());
            Assert.Equal(50, usersDocument.RootElement.GetProperty("pageSize").GetInt32());
            Assert.Equal(4, usersDocument.RootElement.GetProperty("total").GetInt32());
            var names = usersDocument.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("userName").GetString())
                .ToArray();
            Assert.Contains(AuthIntegrationHelper.AdminUserName, names);
            Assert.Contains(operatorName, names);
            Assert.Contains(readerName, names);
            Assert.Contains(auditorName, names);
        }

        using var operatorClient = await AuthIntegrationHelper.LoginAsync(listenUrl, operatorName, operatorPassword);
        var operatorMe = await operatorClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal("operator", operatorMe.GetProperty("role").GetString());
        Assert.False(operatorMe.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await operatorClient.GetAsync("/api/v1/nodes")).StatusCode);
        var operatorInvalidRoute = await operatorClient.PostAsJsonAsync("/api/v1/routes", new { });
        Assert.Equal(HttpStatusCode.BadRequest, operatorInvalidRoute.StatusCode);
        Assert.Contains(
            "VALIDATION_FAILED",
            await operatorInvalidRoute.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/v1/auth/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/v1/auth/tokens")).StatusCode);

        using var readerClient = await AuthIntegrationHelper.LoginAsync(listenUrl, readerName, readerPassword);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync("/api/v1/nodes")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync("/api/v1/routes", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.GetAsync("/api/v1/auth/users")).StatusCode);

        using var auditorClient = await AuthIntegrationHelper.LoginAsync(listenUrl, auditorName, auditorPassword);
        var auditorMe = await auditorClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal("auditor", auditorMe.GetProperty("role").GetString());
        Assert.True(auditorMe.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await auditorClient.GetAsync("/api/v1/nodes")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await auditorClient.PostAsJsonAsync("/api/v1/routes", new { })).StatusCode);

        var roleChange = await admin.PostAsJsonAsync(
            $"/api/v1/auth/users/{readerName}/role",
            new { role = "operator" });
        Assert.Equal(HttpStatusCode.OK, roleChange.StatusCode);
        Assert.Equal("operator", (await roleChange.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
        using var promotedClient = await AuthIntegrationHelper.LoginAsync(listenUrl, readerName, readerPassword);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await promotedClient.PostAsJsonAsync("/api/v1/routes", new { })).StatusCode);

        var disableOperator = await admin.PostAsJsonAsync(
            $"/api/v1/auth/users/{operatorName}/enabled",
            new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, disableOperator.StatusCode);
        Assert.False((await disableOperator.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());
        var (disabledStatus, _) = await AttemptLoginAsync(listenUrl, operatorName, operatorPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, disabledStatus);

        var enableOperator = await admin.PostAsJsonAsync(
            $"/api/v1/auth/users/{operatorName}/enabled",
            new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, enableOperator.StatusCode);
        using var reenabledOperator = await AuthIntegrationHelper.LoginAsync(listenUrl, operatorName, operatorPassword);

        const string resetAuditorPassword = "Auditor!Reset456";
        var resetPassword = await admin.PostAsJsonAsync(
            $"/api/v1/auth/users/{auditorName}/password",
            new { password = resetAuditorPassword, mustChangePassword = true });
        Assert.Equal(HttpStatusCode.OK, resetPassword.StatusCode);
        var resetResponseJson = await resetPassword.Content.ReadAsStringAsync();
        Assert.DoesNotContain(resetAuditorPassword, resetResponseJson, StringComparison.Ordinal);
        Assert.DoesNotContain(auditorPassword, resetResponseJson, StringComparison.Ordinal);
        var (oldPasswordStatus, _) = await AttemptLoginAsync(listenUrl, auditorName, auditorPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordStatus);

        using var resetAuditorClient = await AuthIntegrationHelper.LoginAsync(
            listenUrl,
            auditorName,
            resetAuditorPassword);
        var resetAuditorMe = await resetAuditorClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.True(resetAuditorMe.GetProperty("mustChangePassword").GetBoolean());

        var lockoutName = $"lockout-{suffix}";
        const string lockoutPassword = "Lockout!Pass123";
        Assert.Equal(
            HttpStatusCode.Created,
            (await admin.PostAsJsonAsync(
                "/api/v1/auth/users",
                new { userName = lockoutName, password = lockoutPassword, role = "readonly", mustChangePassword = false })).StatusCode);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var (wrongStatus, _) = await AttemptLoginAsync(listenUrl, lockoutName, "WrongLockout!123");
            Assert.Equal(HttpStatusCode.Unauthorized, wrongStatus);
        }

        var (lockedCorrectStatus, _) = await AttemptLoginAsync(listenUrl, lockoutName, lockoutPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, lockedCorrectStatus);

        await using (var verification = CreateContext())
        {
            var lockedUser = await verification.AppUsers
                .AsNoTracking()
                .SingleAsync(user => user.UserName == lockoutName);
            Assert.NotNull(lockedUser.LockedUntil);
            Assert.True(lockedUser.LockedUntil > DateTimeOffset.UtcNow);
            Assert.Equal(0, lockedUser.FailedLoginAttempts);
        }

        const string lockoutResetPassword = "Lockout!Reset456";
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.PostAsJsonAsync(
                $"/api/v1/auth/users/{lockoutName}/password",
                new { password = lockoutResetPassword, mustChangePassword = false })).StatusCode);
        using var unlockedClient = await AuthIntegrationHelper.LoginAsync(
            listenUrl,
            lockoutName,
            lockoutResetPassword);

        var logoutResponse = await admin.PostAsync("/logout", null);
        Assert.Equal(HttpStatusCode.Redirect, logoutResponse.StatusCode);
        Assert.EndsWith("/login", logoutResponse.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/v1/auth/me")).StatusCode);

        await using (var verification = CreateContext())
        {
            var audits = await verification.AuditEvents.AsNoTracking().ToListAsync();
            Assert.Contains(
                audits,
                audit => audit.Actor == "system"
                    && audit.Action == AuthAuditActions.Bootstrap
                    && audit.Resource == "user:admin"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.Login
                    && audit.Resource == "user:admin"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.Login
                    && audit.Resource == "user:admin"
                    && audit.Outcome == AuditOutcome.Failure);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.UserCreated
                    && audit.Resource == $"user:{operatorName}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.UserCreated
                    && audit.Resource == $"user:{operatorName}"
                    && audit.Outcome == AuditOutcome.Failure);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.UserRoleChanged
                    && audit.Resource == $"user:{readerName}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.UserEnabledChanged
                    && audit.Resource == $"user:{operatorName}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.UserPasswordReset
                    && audit.Resource == $"user:{auditorName}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == readerName
                    && audit.Action == AuthAuditActions.AuthorizationDenied
                    && audit.Resource == "POST /api/v1/routes"
                    && audit.Outcome == AuditOutcome.Denied);
            Assert.Contains(
                audits,
                audit => audit.Actor == operatorName
                    && audit.Action == AuthAuditActions.AuthorizationDenied
                    && audit.Resource == "GET /api/v1/auth/users"
                    && audit.Outcome == AuditOutcome.Denied);
            Assert.Contains(
                audits,
                audit => audit.Actor == operatorName
                    && audit.Action == AuthAuditActions.AuthorizationDenied
                    && audit.Resource == "GET /api/v1/auth/tokens"
                    && audit.Outcome == AuditOutcome.Denied);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.Logout
                    && audit.Resource == "user:admin"
                    && audit.Outcome == AuditOutcome.Success);

            Assert.DoesNotContain(
                audits,
                audit => audit.Actor.Contains(AuthIntegrationHelper.AdminPassword, StringComparison.Ordinal)
                    || audit.Resource.Contains(operatorPassword, StringComparison.Ordinal)
                    || audit.Resource.Contains(readerPassword, StringComparison.Ordinal)
                    || audit.Resource.Contains(resetAuditorPassword, StringComparison.Ordinal));
        }

        AssertLogsDoNotLeakSecrets(
            apiProcess.Output,
            AuthIntegrationHelper.AdminPassword,
            operatorPassword,
            readerPassword,
            auditorPassword,
            resetAuditorPassword,
            lockoutPassword,
            lockoutResetPassword);

        TryDeleteDirectory(dataRoot);
    }

    [Fact]
    public async Task ApiTokens_AuthenticateAndEnforceRoleExpiryAndRevocation()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("auth-tokens");
        var (process, listenUrl) = await StartApiAsync("auth-tokens", dataRoot);
        await using var apiProcess = process;
        using var admin = await AuthIntegrationHelper.LoginAsync(listenUrl);

        var readerTokenResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "ci-reader-token", role = "readonly", expiresAt = (DateTimeOffset?)null });
        Assert.Equal(HttpStatusCode.Created, readerTokenResponse.StatusCode);
        var readerTokenJson = await readerTokenResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("tokenHash", readerTokenJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("salt", readerTokenJson, StringComparison.OrdinalIgnoreCase);
        using var readerTokenDocument = JsonDocument.Parse(readerTokenJson);
        var readerTokenElement = readerTokenDocument.RootElement;
        var readerTokenId = readerTokenElement.GetProperty("id").GetGuid();
        var readerTokenPrefix = readerTokenElement.GetProperty("prefix").GetString();
        var rawReaderToken = readerTokenElement.GetProperty("token").GetString();
        Assert.NotNull(readerTokenPrefix);
        Assert.Equal(8, readerTokenPrefix!.Length);
        Assert.NotNull(rawReaderToken);
        Assert.Matches(RawTokenPattern, rawReaderToken!);
        Assert.Contains($"_{readerTokenPrefix}_", rawReaderToken!, StringComparison.Ordinal);

        using var readerTokenClient = AuthIntegrationHelper.CreateApiKeyClient(listenUrl, rawReaderToken!);
        var tokenMe = await readerTokenClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal("ci-reader-token", tokenMe.GetProperty("userName").GetString());
        Assert.Equal("readonly", tokenMe.GetProperty("role").GetString());
        Assert.Equal("ApiKey", tokenMe.GetProperty("authenticationMethod").GetString());
        Assert.Equal(readerTokenId.ToString(), tokenMe.GetProperty("tokenId").GetString());
        Assert.False(tokenMe.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await readerTokenClient.GetAsync("/api/v1/nodes")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await readerTokenClient.PostAsJsonAsync("/api/v1/routes", new { })).StatusCode);

        var operatorTokenResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "ci-operator-token", role = "operator", expiresAt = (DateTimeOffset?)null });
        Assert.Equal(HttpStatusCode.Created, operatorTokenResponse.StatusCode);
        var operatorTokenElement = await operatorTokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        var operatorTokenId = operatorTokenElement.GetProperty("id").GetGuid();
        var rawOperatorToken = operatorTokenElement.GetProperty("token").GetString();
        Assert.NotNull(rawOperatorToken);
        Assert.Matches(RawTokenPattern, rawOperatorToken!);
        using var operatorTokenClient = AuthIntegrationHelper.CreateApiKeyClient(listenUrl, rawOperatorToken!);
        var operatorRoute = await operatorTokenClient.PostAsJsonAsync("/api/v1/routes", new { });
        Assert.Equal(HttpStatusCode.BadRequest, operatorRoute.StatusCode);
        Assert.Contains(
            "VALIDATION_FAILED",
            await operatorRoute.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorTokenClient.GetAsync("/api/v1/auth/tokens")).StatusCode);

        using var invalidKeyClient = AuthIntegrationHelper.CreateApiKeyClient(
            listenUrl,
            "ifg_INVALID1_0000000000000000000000000000000000000000000000000000000000000000");
        var invalidKeyResponse = await invalidKeyClient.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, invalidKeyResponse.StatusCode);
        Assert.Contains(
            "ApiKey",
            invalidKeyResponse.Headers.WwwAuthenticate.Select(item => item.ToString()),
            StringComparer.Ordinal);

        var invalidRoleResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "invalid-role", role = "superuser", expiresAt = (DateTimeOffset?)null });
        Assert.Equal(HttpStatusCode.BadRequest, invalidRoleResponse.StatusCode);
        Assert.Contains(
            "AUTH_VALIDATION_FAILED",
            await invalidRoleResponse.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var blankNameResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "  ", role = "readonly", expiresAt = (DateTimeOffset?)null });
        Assert.Equal(HttpStatusCode.BadRequest, blankNameResponse.StatusCode);

        var pastExpiryResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "past-expiry", role = "readonly", expiresAt = DateTimeOffset.UtcNow.AddMinutes(-5) });
        Assert.Equal(HttpStatusCode.BadRequest, pastExpiryResponse.StatusCode);

        var listResponse = await admin.GetAsync("/api/v1/auth/tokens");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var listJson = await listResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain(rawReaderToken!, listJson, StringComparison.Ordinal);
        Assert.DoesNotContain(rawOperatorToken!, listJson, StringComparison.Ordinal);
        Assert.DoesNotContain("tokenHash", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("salt", listJson, StringComparison.OrdinalIgnoreCase);
        using (var listDocument = JsonDocument.Parse(listJson))
        {
            var readerListItem = listDocument.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == readerTokenId);
            Assert.Equal(readerTokenPrefix, readerListItem.GetProperty("prefix").GetString());
            Assert.False(readerListItem.GetProperty("isRevoked").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, readerListItem.GetProperty("lastUsedAt").ValueKind);
        }

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await admin.DeleteAsync($"/api/v1/auth/tokens/{readerTokenId:D}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await admin.DeleteAsync($"/api/v1/auth/tokens/{readerTokenId:D}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await readerTokenClient.GetAsync("/api/v1/auth/me")).StatusCode);

        var missingRevoke = await admin.DeleteAsync($"/api/v1/auth/tokens/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, missingRevoke.StatusCode);
        Assert.Contains(
            "AUTH_TOKEN_NOT_FOUND",
            await missingRevoke.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var expiringTokenResponse = await admin.PostAsJsonAsync(
            "/api/v1/auth/tokens",
            new { name = "expiring-token", role = "readonly", expiresAt = DateTimeOffset.UtcNow.AddMinutes(5) });
        Assert.Equal(HttpStatusCode.Created, expiringTokenResponse.StatusCode);
        var expiringTokenElement = await expiringTokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        var expiringTokenId = expiringTokenElement.GetProperty("id").GetGuid();
        var rawExpiringToken = expiringTokenElement.GetProperty("token").GetString();
        Assert.NotNull(rawExpiringToken);
        await using (var context = CreateContext())
        {
            var entity = await context.ApiTokens.SingleAsync(token => token.Id == expiringTokenId);
            entity.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await context.SaveChangesAsync();
        }

        using var expiredClient = AuthIntegrationHelper.CreateApiKeyClient(listenUrl, rawExpiringToken!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync("/api/v1/auth/me")).StatusCode);

        await using (var verification = CreateContext())
        {
            var storedReaderToken = await verification.ApiTokens
                .AsNoTracking()
                .SingleAsync(token => token.Id == readerTokenId);
            Assert.NotEqual(rawReaderToken, storedReaderToken.TokenHash);
            Assert.True(storedReaderToken.IsRevoked);
            Assert.NotNull(storedReaderToken.RevokedAt);
            Assert.NotNull(storedReaderToken.LastUsedAt);

            Assert.Equal(
                HttpStatusCode.NoContent,
                (await admin.DeleteAsync($"/api/v1/auth/tokens/{operatorTokenId:D}")).StatusCode);

            var audits = await verification.AuditEvents.AsNoTracking().ToListAsync();
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.TokenCreated
                    && audit.Resource == $"api_token:{readerTokenId:D}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.TokenRevoked
                    && audit.Resource == $"api_token:{readerTokenId:D}"
                    && audit.Outcome == AuditOutcome.Success);
            Assert.Contains(
                audits,
                audit => audit.Actor == "admin"
                    && audit.Action == AuthAuditActions.TokenRevoked
                    && audit.Outcome == AuditOutcome.Failure);
            Assert.Contains(
                audits,
                audit => audit.Actor == "ci-reader-token"
                    && audit.Action == AuthAuditActions.AuthorizationDenied
                    && audit.Resource == "POST /api/v1/routes"
                    && audit.Outcome == AuditOutcome.Denied);
            Assert.Contains(
                audits,
                audit => audit.Actor == "ci-operator-token"
                    && audit.Action == AuthAuditActions.AuthorizationDenied
                    && audit.Resource == "GET /api/v1/auth/tokens"
                    && audit.Outcome == AuditOutcome.Denied);
            Assert.DoesNotContain(
                audits,
                audit => audit.Actor.Contains(rawReaderToken!, StringComparison.Ordinal)
                    || audit.Resource.Contains(rawReaderToken!, StringComparison.Ordinal)
                    || audit.Actor.Contains(rawOperatorToken!, StringComparison.Ordinal)
                    || audit.Resource.Contains(rawOperatorToken!, StringComparison.Ordinal));
        }

        AssertLogsDoNotLeakSecrets(
            apiProcess.Output,
            AuthIntegrationHelper.AdminPassword,
            rawReaderToken!,
            rawOperatorToken!,
            rawExpiringToken!);

        TryDeleteDirectory(dataRoot);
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
        var listenUrl = $"http://127.0.0.1:{apiPort}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway {instanceName}",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            return (process, listenUrl);
        }
        catch (Exception exception)
        {
            await process.DisposeAsync();
            throw new InvalidOperationException(
                $"API host failed to start: {exception.Message}{Environment.NewLine}{process.Output}",
                exception);
        }
    }

    private static async Task<(HttpClient Client, string[] SetCookies)> LoginForCookieAssertionAsync(
        string listenUrl)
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
        try
        {
            var response = await client.PostAsync(
                "/login",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["username"] = AuthIntegrationHelper.AdminUserName,
                    ["password"] = AuthIntegrationHelper.AdminPassword,
                }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
                ? values.ToArray()
                : [];
            response.Dispose();
            return (client, setCookies);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> AttemptLoginAsync(
        string listenUrl,
        string userName,
        string password)
    {
        var cookies = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
            AllowAutoRedirect = false,
            UseCookies = true,
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(listenUrl),
        };
        using var response = await client.PostAsync(
            "/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = userName,
                ["password"] = password,
            }));
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, body);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static void AssertLogsDoNotLeakSecrets(string output, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // 进程刚退出时密钥目录可能仍被短暂占用，忽略临时目录清理失败。
        }
        catch (UnauthorizedAccessException)
        {
            // 忽略临时目录清理失败。
        }
    }
}

/// <summary>
/// 验证引导管理员仅首次启动创建且后续启动不重复创建。
/// </summary>
public sealed class AuthBootstrapIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task BootstrapAdmin_IsCreatedOnceAndAudited()
    {
        var dataRootA = AuthIntegrationHelper.CreateDataRoot("auth-bootstrap-a");
        var processA = await StartApiAsync("auth-bootstrap-a", dataRootA, "admin", AuthIntegrationHelper.AdminPassword);
        await using var _ = processA.Process;
        using var adminA = await AuthIntegrationHelper.LoginAsync(processA.ListenUrl);

        var usersResponse = await adminA.GetAsync("/api/v1/auth/users");
        Assert.Equal(HttpStatusCode.OK, usersResponse.StatusCode);
        using (var users = JsonDocument.Parse(await usersResponse.Content.ReadAsStringAsync()))
        {
            var user = Assert.Single(users.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("admin", user.GetProperty("userName").GetString());
            Assert.Equal("admin", user.GetProperty("role").GetString());
            Assert.True(user.GetProperty("mustChangePassword").GetBoolean());
        }

        await using (var context = CreateContext())
        {
            var audits = await context.AuditEvents.AsNoTracking()
                .Where(audit => audit.Action == AuthAuditActions.Bootstrap)
                .ToListAsync();
            Assert.Single(audits);
            Assert.Equal("system", audits[0].Actor);
            Assert.Equal("user:admin", audits[0].Resource);
            Assert.Equal(AuditOutcome.Success, audits[0].Outcome);
        }

        var dataRootB = AuthIntegrationHelper.CreateDataRoot("auth-bootstrap-b");
        var processB = await StartApiAsync(
            "auth-bootstrap-b",
            dataRootB,
            "other-admin",
            "OtherAdmin!Pass789");
        await using var __ = processB.Process;
        using var adminB = await AuthIntegrationHelper.LoginAsync(
            processB.ListenUrl,
            "admin",
            AuthIntegrationHelper.AdminPassword);

        var usersResponseB = await adminB.GetAsync("/api/v1/auth/users");
        Assert.Equal(HttpStatusCode.OK, usersResponseB.StatusCode);
        using (var users = JsonDocument.Parse(await usersResponseB.Content.ReadAsStringAsync()))
        {
            var user = Assert.Single(users.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("admin", user.GetProperty("userName").GetString());
        }

        var (otherAttemptStatus, _) = await AttemptLoginAsync(
            processB.ListenUrl,
            "other-admin",
            "OtherAdmin!Pass789");
        Assert.Equal(HttpStatusCode.Unauthorized, otherAttemptStatus);

        await using (var context = CreateContext())
        {
            var bootstrapCount = await context.AuditEvents.AsNoTracking()
                .CountAsync(audit => audit.Action == AuthAuditActions.Bootstrap);
            Assert.Equal(1, bootstrapCount);
        }

        Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, processA.Process.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, processB.Process.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("OtherAdmin!Pass789", processB.Process.Output, StringComparison.Ordinal);
    }

    private async Task<(BackgroundProcess Process, string ListenUrl)> StartApiAsync(
        string instanceName,
        string dataRoot,
        string adminUserName,
        string adminPassword)
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway {instanceName}",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot, adminUserName, adminPassword);
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            return (process, listenUrl);
        }
        catch (Exception exception)
        {
            await process.DisposeAsync();
            throw new InvalidOperationException(
                $"API host failed to start: {exception.Message}{Environment.NewLine}{process.Output}",
                exception);
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> AttemptLoginAsync(
        string listenUrl,
        string userName,
        string password)
    {
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(listenUrl),
        };
        using var response = await client.PostAsync(
            "/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = userName,
                ["password"] = password,
            }));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }
}
