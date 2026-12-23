using Jellyfin.Plugin.RatingsRecs.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// Answers 503 while the plugin is switched off in its settings (docs/REVIEW.md API-7: "Enabled" means the plugin is inert).
/// The status and web asset endpoints stay available so the settings page can still show and switch it back on.
/// Also turns a write to a read-only rating file into 409 with its reason instead of Jellyfin's generic 500 (FILE-2).
/// </summary>
public sealed class RequiresEnabledAttribute : ActionFilterAttribute
{
    /// <inheritdoc />
    public override void OnActionExecuted(ActionExecutedContext context)
    {
        System.ArgumentNullException.ThrowIfNull(context);
        if (context.Exception is Ratings.ReadOnlyRatingsException readOnly)
        {
            context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status409Conflict, Detail = readOnly.Message })
            {
                StatusCode = StatusCodes.Status409Conflict,
            };
            context.ExceptionHandled = true;
        }
    }

    /// <inheritdoc />
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        System.ArgumentNullException.ThrowIfNull(context);
        var config = context.HttpContext.RequestServices.GetService<IPluginConfigProvider>();
        if (config is not null && !config.Current.Enabled)
        {
            context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status503ServiceUnavailable, Detail = "Rate & Recommend is switched off in its settings." })
            {
                StatusCode = StatusCodes.Status503ServiceUnavailable,
            };
        }
    }
}
