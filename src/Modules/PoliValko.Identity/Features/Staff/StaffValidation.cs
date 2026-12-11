using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Identity.Features.Staff;

internal static class StaffValidation
{
    private static readonly string[] SystemActors =
        ["автоматично", "платіжна система", "покупець", "навколо", "розклад", "запит з консолі", "система"];

    public static async Task<IDbContextTransaction> BeginChangeAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Serialize staff and role mutations while checking what the actor can grant or revoke.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity.roles WHERE is_superuser FOR UPDATE", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public static string? ValidateName(string? value, Dictionary<string, string[]> errors)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            errors["displayName"] = ["Вкажіть ім'я до 100 символів. Його видно в історії замовлень."];
        }

        return name;
    }

    public static async Task ValidateNameIsFreeAsync(
        string? name, string? exceptUserId, PoliValkoDbContext db, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (name is null || errors.ContainsKey("displayName"))
        {
            return;
        }

        var lowered = name.ToLower();
        if (SystemActors.Contains(lowered))
        {
            errors["displayName"] = ["Це ім'я використовує система в історії замовлень. Оберіть інше."];
            return;
        }

        if (await db.Users.AnyAsync(u => u.Id != exceptUserId && u.DisplayName.ToLower() == lowered, ct))
        {
            errors["displayName"] = ["Таке ім'я вже має інший працівник. У журналі дій їх не можна буде розрізнити."];
        }
    }

    public static async Task<StaffRole?> ValidateRoleAsync(string? roleId, PoliValkoDbContext db, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var role = string.IsNullOrWhiteSpace(roleId) ? null : await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roleId, ct);
        if (role is null)
        {
            errors["roleId"] = ["Оберіть роль працівника."];
        }

        return role;
    }

    public static async Task<ProblemHttpResult?> CanGrantAsync(StaffAccess? me, StaffRole role, PoliValkoDbContext db, CancellationToken ct)
    {
        if (me is null || !me.Has(PermissionKeys.StaffUsersManage))
        {
            return Forbidden("Немає доступу до керування працівниками.");
        }

        if (me.IsSuperuser)
        {
            return null;
        }

        if (role.IsSuperuser)
        {
            return Forbidden("Роль адміністратора призначає лише адміністратор.");
        }

        var keys = await db.RolePermissions.AsNoTracking().Where(p => p.RoleId == role.Id).Select(p => p.Key).ToListAsync(ct);
        return keys.All(me.Has) ? null : Forbidden("Ця роль має права, яких немає у вас.");
    }

    public static async Task<ProblemHttpResult?> CanManageAsync(StaffAccess? me, StaffUser user, PoliValkoDbContext db, CancellationToken ct)
    {
        if (me is null || !me.Has(PermissionKeys.StaffUsersManage))
        {
            return Forbidden("Немає доступу до керування працівниками.");
        }

        if (me.IsSuperuser)
        {
            return null;
        }

        var current = await StaffMapping.StaffRolesOf(db, user.Id).AsNoTracking().FirstOrDefaultAsync(ct);
        return current is null ? null : await CanGrantAsync(me, current, db, ct);
    }

    public static async Task<bool> IsLastActiveSuperuserAsync(PoliValkoDbContext db, StaffUser user, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var superusers = await (
                from link in db.UserRoles
                join role in db.Roles on link.RoleId equals role.Id
                where role.IsSuperuser
                join u in db.Users on link.UserId equals u.Id
                where u.LockoutEnd == null || u.LockoutEnd <= now
                select u.Id)
            .Distinct()
            .ToListAsync(ct);
        return superusers.Count == 1 && superusers[0] == user.Id;
    }

    public static ProblemHttpResult LastSuperuser() =>
        Problems.Create(StatusCodes.Status409Conflict, "staff.last_superuser", "Це останній активний адміністратор", "Спершу призначте роль адміністратора іншому працівнику.");

    public static ProblemHttpResult UpdateConflict() =>
        Problems.Create(StatusCodes.Status409Conflict, "staff.concurrent_update", "Не вдалося зберегти зміни працівника", "Оновіть сторінку й повторіть дію.");

    public static Dictionary<string, string[]> ToErrors(IdentityResult result, string field = "password")
    {
        var messages = result.Errors.Select(e => e.Code switch
        {
            "PasswordTooShort" => "Пароль має містити щонайменше 10 символів.",
            "PasswordRequiresDigit" => "Додайте в пароль цифру.",
            "PasswordRequiresLower" => "Додайте в пароль малу літеру.",
            "PasswordRequiresUpper" => "Додайте в пароль велику літеру.",
            "PasswordRequiresNonAlphanumeric" => "Додайте в пароль символ, що не є літерою чи цифрою.",
            "PasswordMismatch" => "Поточний пароль неправильний.",
            "DuplicateUserName" => "Працівник з таким логіном уже є.",
            "DuplicateEmail" => "Працівник із такою електронною поштою вже є.",
            "InvalidUserName" => "Логін може містити лише латинські літери, цифри та символи . _ - @ +",
            "InvalidEmail" => "Перевірте електронну пошту.",
            "PasswordRequiresUniqueChars" => "Пароль має містити більше різних символів.",
            "ConcurrencyFailure" => "Дані працівника щойно змінилися. Оновіть сторінку й повторіть дію.",
            "UserLockoutNotEnabled" => "Для цього працівника блокування недоступне.",
            "UserAlreadyHasPassword" => "Пароль для працівника вже встановлено.",
            "InvalidToken" => "Посилання або код недійсні. Спробуйте ще раз.",
            _ => "Не вдалося виконати дію. Перевірте введені дані.",
        }).Distinct().ToArray();
        var key = result.Errors.Any(e => e.Code.Contains("UserName", StringComparison.Ordinal))
            ? "userName"
            : result.Errors.Any(e => e.Code.Contains("Email", StringComparison.Ordinal))
                ? "email"
                : field;
        return new() { [key] = messages };
    }

    public static bool IsValidUserName(string value)
    {
        if (value.Length < 3 || value.Length > 100)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '@' or '+'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSelf(ClaimsPrincipal me, StaffUser user) => me.FindFirstValue(ClaimTypes.NameIdentifier) == user.Id;

    private static ProblemHttpResult Forbidden(string detail) =>
        Problems.Create(StatusCodes.Status403Forbidden, "staff.escalation", "Недостатньо прав", detail);
}
