namespace ImagingFlow.Gateway.Auth;

public static class ClaimTypes
{
    public const string UserName = System.Security.Claims.ClaimTypes.Name;

    public const string UserId = System.Security.Claims.ClaimTypes.NameIdentifier;

    public const string Role = System.Security.Claims.ClaimTypes.Role;

    public const string TokenId = "gateway:token_id";

    public const string MustChangePassword = "gateway:must_change_password";
}
