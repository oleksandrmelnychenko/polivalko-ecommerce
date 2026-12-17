using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Identity.Features.Auth;
using PoliValko.Identity.Features.Permissions;
using PoliValko.Identity.Features.Roles;
using PoliValko.Identity.Features.Staff;
using PoliValko.Identity.Features.TwoFactor;
using PoliValko.Identity.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Identity;

public static class IdentityModule
{
    public const string CookieName = "pv_console";

    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddIdentityCore<StaffUser>(options =>
            {
                options.User.RequireUniqueEmail = false;
                options.Password.RequiredLength = 10;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<StaffRole>()
            .AddEntityFrameworkStores<PoliValkoDbContext>()
            .AddSignInManager()
            .AddTokenProvider<AuthenticatorTokenProvider<StaffUser>>(TokenOptions.DefaultAuthenticatorProvider)
            .AddClaimsPrincipalFactory<StaffClaimsFactory>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddSessionCookieProtection(IdentityConstants.ApplicationScheme);
        services.AddSessionCookieProtection(IdentityConstants.ExternalScheme);
        services.AddSessionCookieProtection(IdentityConstants.TwoFactorRememberMeScheme);
        services.AddSessionCookieProtection(IdentityConstants.TwoFactorUserIdScheme);
        var secureCookies = configuration["Site:PublicUrl"]?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true
            ? CookieSecurePolicy.Always
            : CookieSecurePolicy.SameAsRequest;

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = secureCookies;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            options.Events.OnRedirectToLogin = context => AuthProblems.WriteUnauthorizedAsync(context.HttpContext);
            options.Events.OnRedirectToAccessDenied = context => AuthProblems.WriteForbiddenAsync(context.HttpContext);
        });

        services.AddAuthorizationBuilder()
            .AddPolicy(StaffPolicies.Admin, policy => policy.AddAuthenticationSchemes(IdentityConstants.ApplicationScheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(async context => context.Resource is HttpContext http && await http.IsStaffAdminAsync(http.RequestAborted)))
            .AddPolicy(StaffPolicies.Staff, policy => policy.AddAuthenticationSchemes(IdentityConstants.ApplicationScheme).RequireAuthenticatedUser());
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddSingleton<StaffAccessEpoch>();
        services.AddScoped<IStaffAccessResolver, StaffAccessResolver>();
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfHeaders.Token;
            options.Cookie.Name = "pv_csrf";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = secureCookies;
        });

        // Every request checks the stamp, so a logout, a lock or a role change ends other sessions at once (one indexed read).
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);

        return services;
    }

    public static RouteGroupBuilder MapConsoleAuthEndpoints(this RouteGroupBuilder console) =>
        AuthEndpoints.Map(console);

    public static RouteGroupBuilder MapConsoleStaffEndpoints(this RouteGroupBuilder console)
    {
        StaffEndpoints.Map(console);
        TwoFactorEndpoints.Map(console);
        RoleEndpoints.Map(console);
        PermissionEndpoints.Map(console);
        return console;
    }

    public static Task SeedUsersAsync(IServiceProvider services, CancellationToken ct = default) =>
        IdentitySeeder.SeedAsync(services, ct);
}
