using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PoliValko.Identity.Features.TwoFactor;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Identity.Features.Staff;

internal static class ResetStaffPassword
{
    public static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string id,
        ResetPasswordRequest request,
        HttpContext http,
        ClaimsPrincipal me,
        UserManager<StaffUser> userManager,
        PoliValkoDbContext db,
        IStaffAccessResolver access,
        IAuditLog audit,
        CancellationToken ct)
    {
        await using var transaction = await StaffValidation.BeginChangeAsync(db, ct);
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return StaffMapping.UserNotFound();
        }

        if (StaffValidation.IsSelf(me, user))
        {
            return Problems.Create(
                StatusCodes.Status409Conflict,
                "auth.self_password_reset",
                "Власний пароль змінюють у меню профілю",
                "Для зміни власного пароля потрібен поточний пароль.");
        }

        if (await StaffValidation.CanManageAsync(await access.GetStaffAccessAsync(me, null, ct), user, db, ct) is { } denied)
        {
            return denied;
        }

        var targetRole = await StaffMapping.StaffRolesOf(db, user.Id).AsNoTracking().FirstOrDefaultAsync(ct);
        if (targetRole?.IsSuperuser == true)
        {
            var twoFactorCode = http.Request.Headers["X-Two-Factor-Code"].ToString();
            if (await SuperuserConfirmation.CheckAsync(me, twoFactorCode, userManager) is { } unconfirmed)
            {
                await transaction.CommitAsync(ct);
                return unconfirmed;
            }
        }

        if (await ValidatePasswordAsync(userManager, user, request.Password) is { } invalid)
        {
            return TypedResults.ValidationProblem(invalid);
        }

        if (!(await userManager.RemovePasswordAsync(user)).Succeeded
            || !(await userManager.AddPasswordAsync(user, request.Password!)).Succeeded)
        {
            return StaffValidation.UpdateConflict();
        }

        audit.Record("user.password_reset", "StaffUser", user.UserName ?? user.Email);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Dictionary<string, string[]>?> ValidatePasswordAsync(UserManager<StaffUser> userManager, StaffUser user, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return new() { ["password"] = ["Вкажіть новий пароль."] };
        }

        foreach (var validator in userManager.PasswordValidators)
        {
            var result = await validator.ValidateAsync(userManager, user, password);
            if (!result.Succeeded)
            {
                return StaffValidation.ToErrors(result);
            }
        }

        return null;
    }
}
