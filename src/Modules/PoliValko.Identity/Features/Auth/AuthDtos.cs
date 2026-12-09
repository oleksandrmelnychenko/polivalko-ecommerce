namespace PoliValko.Identity.Features.Auth;

public sealed record LoginRequest(string? Email, string? Password, string? TwoFactorCode = null, string? Login = null);

public sealed record StaffMeDto(string Email, string DisplayName, string RoleId, string RoleName, string Id = "", string UserName = "");
