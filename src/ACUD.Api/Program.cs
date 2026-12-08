using System.Threading.RateLimiting;
using System.Net;
using ACUD.Api;
using ACUD.Api.Controllers;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("ACUD")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__ACUD before starting the API.");
builder.Services.AddDbContext<ACUDDbContext>(options =>
    options.UseNpgsql(connection, provider => provider.UseNetTopologySuite()));
builder.Services.AddIdentityCore<ACUDUser>(options =>
    {
        options.Password.RequiredLength = 12;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddSignInManager()
    .AddEntityFrameworkStores<ACUDDbContext>();
builder.Services.AddAuthentication(SessionAuthentication.Name)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthentication>(SessionAuthentication.Name, _ => { });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    foreach (var action in Enum.GetValues<AccessAction>())
        options.AddPolicy(action.ToString(), policy => policy.RequireAuthenticatedUser().AddRequirements(new GrantRequirement(action)));
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAuthorizationHandler, GrantAuthorization>();
builder.Services.AddScoped<AccessCatalog>();
builder.Services.AddScoped<LocalSessions>();
builder.Services.AddScoped<AccountChanges>();
builder.Services.AddScoped<ParcelReads>();
builder.Services.AddScoped<MapTiles>();
builder.Services.AddSingleton<MapTileCache>();
builder.Services.AddScoped<DocumentStore>();
builder.Services.AddScoped<OfficialIntake>();
builder.Services.AddScoped<TicketWork>();
builder.Services.AddScoped<LegacyBackfill>();
builder.Services.AddScoped<WorkSignals>();
builder.Services.AddHostedService<FileMirrorWorker>();
builder.Services.AddSingleton<ObjectMirror>();
builder.Services.AddSingleton(new IntakeStorage(builder.Configuration["ACUD:Storage:DefaultRootId"]
    ?? (builder.Environment.IsDevelopment() ? "local-development" : ""),
    builder.Configuration.GetValue<long?>("ACUD:Storage:MaxStoredSourceBytes")));
builder.Services.AddScoped<DirectMessages>();
builder.Services.AddSignalR();
builder.Services.AddScoped<FeatureDocumentUploadAccess>();
var attachmentBytes = builder.Configuration.GetValue("ACUD:AttachmentMaxBytes", AttachmentLimits.DefaultFileBytes);
if (attachmentBytes is < 1 or > AttachmentLimits.DefaultFileBytes)
    throw new InvalidOperationException("ACUD:AttachmentMaxBytes must be between 1 and 26214400.");
builder.Services.AddSingleton(new AttachmentLimits(attachmentBytes));
builder.Services.AddScoped<SheetStaging>();
builder.Services.AddScoped<ShapefileImports>();
builder.Services.AddHttpClient("shapefile-reader",client =>
{
    if (builder.Configuration["ACUD:ShapefileOrigin"] is { Length: > 0 } origin)
        client.BaseAddress = new Uri(origin,UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(55);
});
builder.Services.AddHttpClient("parcel-pdf", client =>
{
    if (builder.Configuration["ACUD:PdfOrigin"] is { Length: > 0 } origin)
        client.BaseAddress = new Uri(origin, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(22);
});
builder.Services.AddScoped<ReviewPublication>();
builder.Services.AddScoped<ReviewWorkflow>();
builder.Services.AddScoped<SpatialEditing>();
var protection = builder.Services.AddDataProtection().SetApplicationName("ACUD");
if (builder.Configuration["ACUD:KeyDirectory"] is { Length: > 0 } keyDirectory)
    protection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-Token";
    options.Cookie.Name = "acud_csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.Cookie.Path = "/";
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

var app = builder.Build();
if (app.Configuration["ACUD:TrustedProxyAddress"] is { Length: > 0 } trustedProxy)
{
    var forwarding = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto };
    forwarding.KnownProxies.Add(IPAddress.Parse(trustedProxy));
    app.UseForwardedHeaders(forwarding);
}
app.UseExceptionHandler();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ACUD API v1"));
}
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if ((context.Request.Path.StartsWithSegments("/api/v1/chat/live") || context.Request.Path.StartsWithSegments("/api/v1/work/live"))
        && !HttpMethods.IsGet(context.Request.Method)
        && !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    await next(context);
});
app.MapHub<ChatHub>("/api/v1/chat/live", options =>
{
    options.Transports = HttpTransportType.LongPolling;
    options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20);
});
app.MapHub<WorkHub>("/api/v1/work/live", options =>
{
    options.Transports = HttpTransportType.LongPolling;
    options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20);
});
app.MapControllers();
app.Run();
