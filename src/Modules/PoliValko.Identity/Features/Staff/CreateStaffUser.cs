using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using PoliValko.Identity.Features.TwoFactor;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Identity.Features.Staff;

internal static class CreateStaffUser
{
    public static async Task<Results<Created<StaffUserDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        CreateStaffUserRequest request,
        ClaimsPrincipal me,
        UserManager<StaffUser> userManager,
        PoliValkoDbContext db,
        IStaffAccessResolver access,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        await using var transaction = await StaffValidation.BeginChangeAsync(db, ct);
        var errors = new Dictionary<string, string[]>();
        var email = request.Email?.Trim();
        if (string.IsNullOrEmpty(email) || email.Length > 200 || !email.Contains('@', StringComparison.Ordinal))
        {
            errors["email"] = ["Вкажіть робочу електронну пошту."];
        }

        var explicitUserName = request.UserName?.Trim();
        string? userName;
        if (!string.IsNullOrEmpty(explicitUserName))
        {
            userName = explicitUserName;
            if (!StaffValidation.IsValidUserName(userName))
            {
                errors["userName"] = ["Логін має містити 3–100 символів: латинські літери, цифри або . _ - @ +"];
            }
            else if (await userManager.FindByNameAsync(userName) is not null)
            {
                errors["userName"] = ["Працівник з таким логіном уже є."];
            }
        }
        else
        {
            userName = email;
            if (!string.IsNullOrEmpty(userName) && !errors.ContainsKey("email") && await userManager.FindByNameAsync(userName) is not null)
            {
                errors["userName"] = ["Ця електронна пошта вже використовується як логін іншого працівника. Вкажіть окремий логін для входу (наприклад, olena або manager2)."];
            }
        }

        var name = StaffValidation.ValidateName(request.DisplayName, errors);
        await StaffValidation.ValidateNameIsFreeAsync(name, null, db, errors, ct);
        var role = await StaffValidation.ValidateRoleAsync(request.RoleId, db, errors, ct);
        if (string.IsNullOrEmpty(request.Password))
        {
            errors["password"] = ["Вкажіть початковий пароль."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var mine = await access.GetStaffAccessAsync(me, null, ct);
        if (await StaffValidation.CanGrantAsync(mine, role!, db, ct) is { } denied)
        {
            return denied;
        }

        if (role!.IsSuperuser && await SuperuserConfirmation.CheckAsync(me, request.TwoFactorCode, userManager) is { } unconfirmed)
        {
            await transaction.CommitAsync(ct);
            return unconfirmed;
        }

        var user = new StaffUser { UserName = userName, Email = email, EmailConfirmed = true, DisplayName = name! };
        var created = await userManager.CreateAsync(user, request.Password!);
        if (!created.Succeeded)
        {
            return TypedResults.ValidationProblem(StaffValidation.ToErrors(created));
        }

        if (!(await userManager.AddToRoleAsync(user, role.Name!)).Succeeded)
        {
            return StaffValidation.UpdateConflict();
        }

        audit.Record("user.created", "StaffUser", user.UserName ?? email, new { userName, email, name, role = role.DisplayName, confirmedByCode = role.IsSuperuser && !string.IsNullOrWhiteSpace(request.TwoFactorCode) });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        access.Invalidate();
        return TypedResults.Created($"/api/v1/console/users/{user.Id}", await StaffMapping.ToDtoAsync(db, user, time, ct));
    }
}
