using TeleHub.Web.Functional;
using TeleHub.Web.Security;

namespace TeleHub.Web.EndpointFilters;

public sealed class AdminAuthEndpointFilter(AdminSessionAuth sessionAuth) : IEndpointFilter
{
    internal const string SessionItemKey = "AdminSession";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var requireCsrf = !HttpMethods.IsGet(httpContext.Request.Method)
            && !HttpMethods.IsHead(httpContext.Request.Method);
        var validation = sessionAuth.ValidateRequestResult(httpContext, requireCsrf);
        if (validation.IsFailure)
        {
            return HttpOutcome.FromError(validation.Error).ToResult(httpContext.TraceIdentifier);
        }

        httpContext.Items[SessionItemKey] = validation.Value;
        return await next(context).ConfigureAwait(false);
    }
}

public static class AdminAuthFilterExtensions
{
    extension(HttpContext context)
    {
        public AdminSessionAuth.SessionPayload? GetAdminSession() =>
            context.Items.TryGetValue(AdminAuthEndpointFilter.SessionItemKey, out var value)
                ? value as AdminSessionAuth.SessionPayload
                : null;
    }
}
