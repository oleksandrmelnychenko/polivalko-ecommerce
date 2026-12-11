using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace PoliValko.Infrastructure.Web;

public static class ProblemDetailsRegistration
{
    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services)
    {
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.AddExceptionHandler<BadRequestExceptionHandler>();

        return services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            problem.Extensions.TryAdd("traceId", Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);

            if (!problem.Extensions.ContainsKey("code"))
            {
                var (code, title) = problem switch
                {
                    HttpValidationProblemDetails => ("validation.failed", "Перевірте введені дані"),
                    _ => problem.Status switch
                    {
                        StatusCodes.Status404NotFound => ("http.not_found", "Не знайдено"),
                        StatusCodes.Status405MethodNotAllowed => ("http.method_not_allowed", "Метод не підтримується"),
                        StatusCodes.Status429TooManyRequests => ("http.too_many_requests", "Забагато запитів"),
                        >= 500 => ("server.error", "Внутрішня помилка сервера"),
                        _ => ("http.error", IsDefaultTitle(problem) ? StatusTitle(problem.Status) : problem.Title!),
                    },
                };
                problem.Extensions["code"] = code;
                problem.Title = title;
            }
            else if (IsDefaultTitle(problem))
            {
                // Results.Problem(...) without an explicit title gets an English reason phrase from ASP.NET.
                problem.Title = problem is HttpValidationProblemDetails ? "Перевірте введені дані" : StatusTitle(problem.Status);
            }

            if (problem.Status >= 500)
            {
                problem.Title = "Внутрішня помилка сервера";
                problem.Detail = null;
            }
        });
    }

    private static readonly HashSet<string> DefaultEnglishTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "One or more validation errors occurred.",
        "An error occurred while processing your request.",
    };

    private static bool IsDefaultTitle(Microsoft.AspNetCore.Mvc.ProblemDetails problem) =>
        string.IsNullOrWhiteSpace(problem.Title)
        || DefaultEnglishTitles.Contains(problem.Title)
        || (problem.Status is { } status && string.Equals(problem.Title, ReasonPhrases.GetReasonPhrase(status), StringComparison.OrdinalIgnoreCase));

    private static string StatusTitle(int? status) => status switch
    {
        StatusCodes.Status400BadRequest => "Некоректний запит",
        StatusCodes.Status401Unauthorized => "Потрібно увійти",
        StatusCodes.Status403Forbidden => "Доступ заборонено",
        StatusCodes.Status404NotFound => "Не знайдено",
        StatusCodes.Status405MethodNotAllowed => "Метод не підтримується",
        StatusCodes.Status406NotAcceptable => "Формат відповіді не підтримується",
        StatusCodes.Status408RequestTimeout => "Час очікування запиту вичерпано",
        StatusCodes.Status409Conflict => "Конфлікт даних",
        StatusCodes.Status410Gone => "Більше недоступно",
        StatusCodes.Status412PreconditionFailed => "Дані змінилися — оновіть сторінку",
        StatusCodes.Status413PayloadTooLarge => "Завеликий запит",
        StatusCodes.Status415UnsupportedMediaType => "Непідтримуваний формат даних",
        StatusCodes.Status422UnprocessableEntity => "Некоректні дані",
        StatusCodes.Status423Locked => "Запис заблоковано",
        StatusCodes.Status428PreconditionRequired => "Потрібне підтвердження запиту",
        StatusCodes.Status429TooManyRequests => "Забагато запитів",
        >= 500 => "Внутрішня помилка сервера",
        _ => "Помилка запиту",
    };
}
