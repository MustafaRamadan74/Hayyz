using System.Threading.RateLimiting;
using System.Net;
using ACUD.Api;
using ACUD.Api.Assistant.Exporting;
using ACUD.Api.Assistant.Layouts;
using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Assistant.Routing;
using ACUD.Api.Assistant.Tools.Common;
using ACUD.Api.Assistant.Tools.Implementations;
using ACUD.Api.Controllers;
using ACUD.Api.Optimization.Services;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
const long maxUploadRequestBytes = 110L * 1024 * 1024;
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxUploadRequestBytes);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxUploadRequestBytes);
var connection = NormalizePostgresConnectionString(builder.Configuration.GetConnectionString("ACUD")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__ACUD before starting the API."));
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
    throw new InvalidOperationException($"ACUD:AttachmentMaxBytes must be between 1 and {AttachmentLimits.DefaultFileBytes}.");
builder.Services.AddSingleton(new AttachmentLimits(attachmentBytes));
builder.Services.AddScoped<SheetStaging>();
builder.Services.AddScoped<ShapefileImports>();
builder.Services.AddHttpClient("shapefile-reader", client =>
{
    if (builder.Configuration["ACUD:ShapefileOrigin"] is { Length: > 0 } origin)
        client.BaseAddress = new Uri(origin, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(180);
});
builder.Services.AddHttpClient("parcel-pdf", client =>
{
    if (builder.Configuration["ACUD:PdfOrigin"] is { Length: > 0 } origin)
        client.BaseAddress = new Uri(origin, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(65);
});
builder.Services.AddHttpClient("openrouter", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient("or-engine", client =>
{
    if (builder.Configuration["ACUD:OrEngine:Origin"] is { Length: > 0 } origin)
        client.BaseAddress = new Uri(origin, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddScoped<SessionContextBuilder>();
builder.Services.AddSingleton<FastPathDetector>();
builder.Services.AddSingleton<NumericFactVerifier>();
builder.Services.AddSingleton<OpenRouterClient>();
builder.Services.AddSingleton<StreamingExcelExporter>();
builder.Services.AddScoped<UsageTelemetryService>();
builder.Services.AddScoped<ExportTokenManager>();
builder.Services.AddScoped<SvgMapBuilder>();
builder.Services.AddScoped<OrEngineClient>();
builder.Services.AddSingleton<FollowupSyncWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FollowupSyncWorker>());
builder.Services.AddScoped<IAssistantTool, SearchParcelsTool>();
builder.Services.AddScoped<IAssistantTool, SearchDocumentsTool>();
builder.Services.AddScoped<IAssistantTool, GetDashboardMetricsTool>();
builder.Services.AddScoped<IAssistantTool, GenerateParcelLayoutTool>();
builder.Services.AddScoped<IAssistantTool, CompareEntitiesTool>();
builder.Services.AddScoped<IAssistantTool, QueryFilteredTableTool>();
builder.Services.AddScoped<IAssistantTool, GetParcelHistoryTool>();
builder.Services.AddScoped<IAssistantTool, RunDataQualityAuditTool>();
builder.Services.AddScoped<IAssistantTool, GenerateExecutiveBriefTool>();
builder.Services.AddScoped<IAssistantTool, OptimizeLandPortfolioTool>();
builder.Services.AddScoped<AssistantOrchestrator>();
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
await ApplyPendingMigrationsAsync(app);
app.Run();

static string NormalizePostgresConnectionString(string raw)
{
    var trimmed = raw.Trim();
    if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
        && !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        return trimmed;

    var uri = new Uri(trimmed);
    var userInfo = uri.UserInfo.Split(':', 2);
    var csb = new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Database = uri.AbsolutePath.TrimStart('/'),
        Username = Uri.UnescapeDataString(userInfo[0]),
        Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
    };
    if (!string.IsNullOrEmpty(uri.Query))
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
            var value = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : string.Empty;
            if (key == "sslmode")
            {
                csb.SslMode = value.ToLowerInvariant() switch
                {
                    "disable" => SslMode.Disable,
                    "allow" => SslMode.Allow,
                    "prefer" => SslMode.Prefer,
                    "verify-ca" => SslMode.VerifyCA,
                    "verify-full" => SslMode.VerifyFull,
                    _ => SslMode.Require,
                };
            }
        }
    }
    return csb.ConnectionString;
}

static async Task ApplyPendingMigrationsAsync(WebApplication app)
{
    await using var scope = app.Services.CreateAsyncScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("StartupMigrations");
    var rawMigrationConnection = app.Configuration["ACUD_MIGRATION_CONNECTION"]
        ?? app.Configuration["ACUD_DEMO_MIGRATION_CONNECTION"];
    var migrationConnection = string.IsNullOrWhiteSpace(rawMigrationConnection)
        ? null
        : NormalizePostgresConnectionString(rawMigrationConnection);
    ACUDDbContext? dedicatedContext = null;
    string[] pending = [];
    try
    {
        var db = migrationConnection is not null
            ? dedicatedContext = new ACUDDbContext(new DbContextOptionsBuilder<ACUDDbContext>()
                .UseNpgsql(migrationConnection, p => p.UseNetTopologySuite()).Options)
            : scope.ServiceProvider.GetRequiredService<ACUDDbContext>();

        pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Length == 0)
            return;

        logger.LogInformation("Applying {Count} pending EF Core migration(s): {Migrations}", pending.Length, string.Join(", ", pending));
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync();

        await using (var lockCmd = conn.CreateCommand())
        {
            lockCmd.CommandText = "SELECT pg_advisory_lock(22992, 9001)";
            await lockCmd.ExecuteNonQueryAsync();
        }
        try
        {
            await db.Database.MigrateAsync();
            logger.LogInformation("Pending migrations applied successfully.");
        }
        finally
        {
            try
            {
                await using var unlockCmd = conn.CreateCommand();
                unlockCmd.CommandText = "SELECT pg_advisory_unlock(22992, 9001)";
                await unlockCmd.ExecuteNonQueryAsync();
            }
            catch (Exception unlockEx)
            {
                logger.LogWarning(unlockEx, "Could not release startup migration advisory lock cleanly.");
            }
        }
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
    {
        logger.LogError(ex,
            "CRITICAL: {Count} pending database migration(s) [{Migrations}] were skipped because the active DB role lacks DDL privilege. Configure ACUD_MIGRATION_CONNECTION with database owner credentials or apply EF Core migrations directly.",
            pending.Length, string.Join(", ", pending));
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Startup migration check failed.");
        throw;
    }
    finally
    {
        if (dedicatedContext is not null)
            await dedicatedContext.DisposeAsync();
    }
}
