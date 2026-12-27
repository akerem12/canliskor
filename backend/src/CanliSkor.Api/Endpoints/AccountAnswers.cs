using CanliSkor.Api.Security;
using CanliSkor.Core.Accounts;

namespace CanliSkor.Api.Endpoints;

/// <summary>What the endpoints about accounts have in common.</summary>
internal static partial class AccountAnswers
{
    private const long MaxBodyBytes = 8 * 1024;

    /// <summary>
    /// Never kept by a browser or a proxy, small, and honest: when the database can't be reached the answer is 503,
    /// never "wrong password", "signed out" or "done".
    /// </summary>
    public static RouteGroupBuilder MapAccountGroup(this IEndpointRouteBuilder app, string prefix, string tag)
    {
        var group = app.MapGroup(prefix).WithTags(tag).WithMaxRequestBodySize(MaxBodyBytes);
        group.AddEndpointFilter(async (context, next) =>
        {
            var response = context.HttpContext.Response;
            response.Headers.CacheControl = "no-store";
            try
            {
                return await next(context);
            }
            catch (AccountStorageException ex)
            {
                LogUnavailable(context.HttpContext.RequestServices.GetRequiredService<ILogger<AccountService>>(), ex.Message);
                response.Headers.RetryAfter = "15";
                return SessionAccess.Problem(StatusCodes.Status503ServiceUnavailable, "unavailable");
            }
            catch (AccountsBusyException)
            {
                response.Headers.RetryAfter = "5";
                return SessionAccess.Problem(StatusCodes.Status503ServiceUnavailable, "busy");
            }
        });
        return group;
    }

    public static IResult Refusal(string code) => SessionAccess.Problem(
        code switch
        {
            "invalid_credentials" => StatusCodes.Status401Unauthorized,
            "email_unverified" or "wrong_password" => StatusCodes.Status403Forbidden,
            "changed_elsewhere" or "try_again" or "import_id_reused" => StatusCodes.Status409Conflict,
            "too_many" => StatusCodes.Status422UnprocessableEntity,
            "mail_unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        },
        code);

    public static IResult TooManyAttempts(HttpContext context)
    {
        context.Response.Headers.RetryAfter = "900";
        return SessionAccess.Problem(StatusCodes.Status429TooManyRequests, "too_many_attempts");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A request about an account was turned away: {Problem}")]
    private static partial void LogUnavailable(ILogger logger, string problem);
}
