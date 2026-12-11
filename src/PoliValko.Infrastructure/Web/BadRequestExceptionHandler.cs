using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace PoliValko.Infrastructure.Web;

internal sealed class BadRequestExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception.GetBaseException() is PostgresException { SqlState: "PV001" })
        {
            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            return await problemDetails.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails =
                {
                    Status = StatusCodes.Status409Conflict,
                    Type = Problems.TypeFor("accounting.period_closed"),
                    Title = "Цей місяць для ФОП уже закрито",
                    Detail = "Перевірте дату операції. Закритий реєстр зберігає проведені на той час операції.",
                    Extensions = { ["code"] = "accounting.period_closed" },
                },
            });
        }
        if (exception is not BadHttpRequestException badRequest)
        {
            return false;
        }

        httpContext.Response.StatusCode = badRequest.StatusCode;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails =
            {
                Status = badRequest.StatusCode,
                Type = Problems.TypeFor("request.invalid"),
                Title = "Некоректний запит",
                Detail = "Дані запиту мають некоректний формат. Оновіть сторінку та спробуйте ще раз.",
                Extensions = { ["code"] = "request.invalid" },
            },
        });
    }
}
