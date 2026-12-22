using System.Text.Encodings.Web;

namespace ImagingFlow.Gateway.ApiHost;

internal static class AuthPageRenderer
{
    public static string RenderLogin(string? errorMessage = null)
    {
        var encodedError = string.IsNullOrWhiteSpace(errorMessage)
            ? string.Empty
            : $"<p role=\"alert\">{HtmlEncoder.Default.Encode(errorMessage)}</p>";

        return $$"""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>ImagingFlow Gateway 登录</title>
</head>
<body>
  <h1>ImagingFlow Gateway 登录</h1>
  {{encodedError}}
  <form method="post" action="/login">
    <p>
      <label for="username">用户名</label>
      <input id="username" name="username" autocomplete="username" required>
    </p>
    <p>
      <label for="password">密码</label>
      <input id="password" name="password" type="password" autocomplete="current-password" required>
    </p>
    <button type="submit">登录</button>
  </form>
</body>
</html>
""";
    }
}
