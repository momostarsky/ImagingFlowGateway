using System.Net;
using ImagingFlow.Gateway.Auth;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// 集成测试认证辅助：配置引导管理员与独立数据根，并通过真实登录端点建立 Cookie 会话。
/// </summary>
public static class AuthIntegrationHelper
{
    public const string AdminUserName = "admin";
    public const string AdminPassword = "GatewayAdmin!2026";

    public static string CreateDataRoot(string prefix)
    {
        return Path.Combine(Path.GetTempPath(), $"ifgw-{prefix}-data-{Guid.NewGuid():N}");
    }

    public static void AddAuthEnvironment(
        IDictionary<string, string?> environment,
        string dataRoot,
        string adminUserName = AdminUserName,
        string adminPassword = AdminPassword)
    {
        environment["Gateway__DataRootPath"] = dataRoot;
        environment["Auth__BootstrapAdminUser"] = adminUserName;
        environment["Auth__BootstrapAdminPasswordHash"] = PasswordHasher.Hash(
            adminPassword,
            PasswordHasher.MinIterations);
    }

    public static async Task<HttpClient> LoginAsync(
        string listenUrl,
        string userName = AdminUserName,
        string password = AdminPassword)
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
                    ["username"] = userName,
                    ["password"] = password,
                }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.NotEmpty(cookies.GetCookies(new Uri(listenUrl)));
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static HttpClient CreateApiKeyClient(string listenUrl, string rawToken)
    {
        var client = new HttpClient
        {
            BaseAddress = new Uri(listenUrl),
        };
        client.DefaultRequestHeaders.Add("X-Api-Key", rawToken);
        return client;
    }
}
