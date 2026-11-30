using Hayyiz.Api.Controllers;
using Hayyiz.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Hayyiz.Api.Security;

public sealed class FeatureDocumentUploadAccess(ParcelReads parcels, DocumentStore documents, IAntiforgery antiforgery,
    IOptions<AntiforgeryOptions> antiforgeryOptions) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var token = context.HttpContext.RequestAborted;
        var actor = SessionAuthentication.UserId(context.HttpContext.User);
        if (!Guid.TryParse(context.RouteData.Values["featureId"]?.ToString(), out var featureId)
            || !await parcels.VisibleAsync(actor, featureId, token)
            || (context.RouteData.Values.TryGetValue("documentId", out var routeDocument)
                && (!Guid.TryParse(routeDocument?.ToString(), out var documentId)
                    || !await documents.HasFeatureDocumentAsync(featureId, documentId, token))))
        {
            context.Result = new NotFoundResult();
            return;
        }

        if (!await documents.CanUploadAsync(featureId, actor, token))
        {
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        var http = context.HttpContext;
        var request = http.Request;
        var header = antiforgeryOptions.Value.HeaderName;
        if (header is null || StringValues.IsNullOrEmpty(request.Headers[header])
            || !await antiforgery.IsRequestValidAsync(http))
        {
            context.Result = new BadRequestResult();
            return;
        }

        if (!request.HasFormContentType)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status415UnsupportedMediaType);
            return;
        }

        if (request.ContentLength > AttachmentLimits.MaxRequestBytes)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
            return;
        }

        try
        {
            // Parse after authorization. Model binding reuses the parsed form.
            await request.ReadFormAsync(token);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
            return;
        }
        catch (InvalidDataException)
        {
            context.Result = new BadRequestResult();
            return;
        }

        await next();
    }
}
