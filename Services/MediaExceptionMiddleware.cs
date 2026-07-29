using TapMood.Api.Contracts;

namespace TapMood.Api.Services;

public sealed class MediaExceptionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (MediaProcessingException error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(ErrorResponse.From(error.Code, error.Message));
        }
        catch (InvalidOperationException error) when (
            !context.Response.HasStarted &&
            error.Message.StartsWith("cloudinary_", StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            await context.Response.WriteAsJsonAsync(
                ErrorResponse.From("cloudinary_failed", "Không thể lưu media. Vui lòng thử lại."));
        }
    }
}
