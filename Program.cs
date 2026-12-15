using System.IO.Compression;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Infrastructure;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Services;
using SupplierSelectionDSS.Web.Extensions;

using SupplierSelectionDSS.Constants;

var builder = WebApplication.CreateBuilder(args);

// =========================================================
// APPLICATION CONFIGURATION
// =========================================================

QuestPDF.Settings.License = LicenseType.Community;

// Memory cache for read-side local caching and multi-instance readiness validation
builder.Services.AddMemoryCache(options =>
{
    options.SizeLimit = 10_000;
});

var multiInstanceOptions = new SupplierSelectionDSS.Models.MultiInstanceOptions();
builder.Configuration.GetSection(SupplierSelectionDSS.Models.MultiInstanceOptions.SectionName).Bind(multiInstanceOptions);
builder.Services.Configure<SupplierSelectionDSS.Models.MultiInstanceOptions>(
    builder.Configuration.GetSection(SupplierSelectionDSS.Models.MultiInstanceOptions.SectionName));

if (!multiInstanceOptions.Enabled)
{
    // Local in-process IDistributedCache fallback ONLY for single-node mode
    builder.Services.AddDistributedMemoryCache();
}
else
{
    if (!multiInstanceOptions.UseDatabaseDataProtectionKeys)
    {
        throw new InvalidOperationException(
            "MultiInstance mode requires MultiInstance:UseDatabaseDataProtectionKeys = true to persist DataProtection keys in SQL Server.");
    }

    var configuredReportsDir = builder.Configuration["Reports:Directory"];
    var effectiveReportsDir = !string.IsNullOrWhiteSpace(configuredReportsDir)
        ? configuredReportsDir.Trim()
        : multiInstanceOptions.SharedReportsDirectory?.Trim();

    if (string.IsNullOrWhiteSpace(effectiveReportsDir) || !Path.IsPathRooted(effectiveReportsDir))
    {
        throw new InvalidOperationException(
            "MultiInstance mode requires an absolute shared reports directory path in Reports:Directory or MultiInstance:SharedReportsDirectory.");
    }
}

if (multiInstanceOptions.Enabled || multiInstanceOptions.UseDatabaseDataProtectionKeys)
{
    builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository, SupplierSelectionDSS.Infrastructure.Security.SqlXmlRepository>();
    var dpBuilder = builder.Services.AddDataProtection()
        .SetApplicationName("SupplierSelectionDSS");
    if (!string.IsNullOrWhiteSpace(multiInstanceOptions.KeyEncryptionCertificatePath))
    {
        var certPath = Path.GetFullPath(multiInstanceOptions.KeyEncryptionCertificatePath.Trim());
        if (!File.Exists(certPath))
        {
            throw new InvalidOperationException(
                $"Configured MultiInstance:KeyEncryptionCertificatePath '{certPath}' does not exist.");
        }

        var cert = Path.GetExtension(certPath).Equals(".cer", StringComparison.OrdinalIgnoreCase)
            ? System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(certPath)
            : System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(
                certPath,
                string.IsNullOrEmpty(multiInstanceOptions.KeyEncryptionCertificatePassword)
                    ? null
                    : multiInstanceOptions.KeyEncryptionCertificatePassword);
        dpBuilder.ProtectKeysWithCertificate(cert);
    }

    builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
        .Configure<Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository>((opts, xmlRepo) =>
        {
            opts.XmlRepository = xmlRepo;
        });
}
else
{
    var keysDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
    Directory.CreateDirectory(keysDirectory);
    builder.Services.AddDataProtection()
        .SetApplicationName("SupplierSelectionDSS")
        .PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
}

builder.Services.AddSingleton<ILoginAttemptService, LoginAttemptService>();

// Rate limiter for authentication endpoints
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("LoginLimiter", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 15,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
});

// =========================================================
// MVC
// =========================================================

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
});

// Response compression for static and dynamic assets (Brotli + Gzip)
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat([
        "image/svg+xml",
        "application/json",
        "text/css",
        "application/javascript"
    ]);
});

builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.AddScoped<SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe>();
builder.Services.AddHealthChecks()
    .AddCheck<SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe>("database", tags: new[] { "ready" });

builder.Services.AddAuthorization();

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(30);
    options.IncludeSubDomains = true;
    options.Preload = false;
});

// =========================================================
// DATABASE
// =========================================================

var connectionString =
    builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Connection string 'DefaultConnection' was not found or is empty.");
}

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseSqlServer(
        connectionString,
        sqlOptions =>
        {
            sqlOptions.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorNumbersToAdd: null);
        });
});

// =========================================================
// APPLICATION SERVICES
// =========================================================

builder.Services.AddScoped<SupplierService>();
builder.Services.AddScoped<ProductGroupService>();
builder.Services.AddScoped<CriteriaService>();

builder.Services.AddScoped<EvaluationBatchService>();
builder.Services.AddScoped<EvaluationService>();
builder.Services.AddScoped<BatchWorkflowReadinessService>();

builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<AuditLogService>();

builder.Services.AddScoped<DashboardService>();

// =========================================================
// AHP
// =========================================================

builder.Services.AddScoped<AHPCalculationService>();
builder.Services.AddScoped<GroupAHPService>();
builder.Services.AddScoped<AHPService>();

// =========================================================
// TOPSIS
// =========================================================

builder.Services.AddScoped<TOPSISCalculationService>();
builder.Services.AddScoped<McdmCrossValidationService>();
builder.Services.AddScoped<TOPSISService>();
builder.Services.AddScoped<SensitivityAnalysisService>();

// =========================================================
// DECISION & REPORTING
// =========================================================

builder.Services.AddScoped<DecisionResultService>();
builder.Services.AddScoped<ReportService>();
builder.Services.Configure<SupplierSelectionDSS.Models.WebhookOptions>(
    builder.Configuration.GetSection(SupplierSelectionDSS.Models.WebhookOptions.SectionName));
builder.Services.AddHttpClient(SupplierSelectionDSS.Infrastructure.Webhooks.OutboundWebhookDispatcher.ClientName);
builder.Services.AddScoped<SupplierSelectionDSS.Infrastructure.Webhooks.IWebhookDispatcher, SupplierSelectionDSS.Infrastructure.Webhooks.OutboundWebhookDispatcher>();
builder.Services.AddScoped<SupplierSelectionDSS.Infrastructure.Webhooks.IWebhookOutboxService, SupplierSelectionDSS.Infrastructure.Webhooks.WebhookOutboxService>();
builder.Services.AddSingleton<SupplierSelectionDSS.Infrastructure.Webhooks.WebhookOutboxDeliveryService>();
builder.Services.AddHostedService<SupplierSelectionDSS.Infrastructure.Webhooks.WebhookOutboxBackgroundWorker>();
builder.Services.AddScoped<OrderAllocationService>();
builder.Services.AddScoped<PostContractReviewService>();
builder.Services.AddScoped<WorkflowNotificationService>();
builder.Services.Configure<SupplierSelectionDSS.Models.AiCopilotOptions>(
    builder.Configuration.GetSection(SupplierSelectionDSS.Models.AiCopilotOptions.SectionName));
builder.Services.AddHttpClient(SupplierSelectionDSS.Infrastructure.AI.MultiProviderAiTransport.ClientName);
builder.Services.AddScoped<SupplierSelectionDSS.Infrastructure.AI.IAiCopilotTransport, SupplierSelectionDSS.Infrastructure.AI.MultiProviderAiTransport>();
builder.Services.AddScoped<RfqDocumentParser>();
builder.Services.AddScoped<SupplierRiskScoringService>();
builder.Services.AddScoped<AiCopilotService>();

// =========================================================
// AUTHENTICATION
// =========================================================

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme =
            CookieAuthenticationDefaults.AuthenticationScheme;

        options.DefaultChallengeScheme =
            CookieAuthenticationDefaults.AuthenticationScheme;

        options.DefaultSignInScheme =
            CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";

        options.Cookie.Name = "SupplierSelectionDSS.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;

        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        options.Events.OnValidatePrincipal = async context =>
        {
            var userIdStr = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var db = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
            var liveUser = await db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.UserId == userId);

            if (liveUser == null || !string.Equals(liveUser.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var cookiePwdStamp = context.Principal?.FindFirstValue(AuthClaimTypes.PasswordStamp);
            if (!string.IsNullOrEmpty(cookiePwdStamp))
            {
                var livePwdStamp = AuthClaimTypes.ComputePasswordStamp(liveUser.PasswordHash);
                if (!string.Equals(cookiePwdStamp, livePwdStamp, StringComparison.Ordinal))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }
            }

            var cookieRole = context.Principal?.FindFirstValue(ClaimTypes.Role);
            var cookieGivenName = context.Principal?.FindFirstValue(ClaimTypes.GivenName);
            if (!string.Equals(cookieRole, liveUser.Role, StringComparison.Ordinal)
                || !string.Equals(cookieGivenName, liveUser.FullName, StringComparison.Ordinal))
            {
                var updatedClaims = new List<Claim>
                {
                    new(ClaimTypes.NameIdentifier, liveUser.UserId.ToString()),
                    new(ClaimTypes.Name, liveUser.Username),
                    new(ClaimTypes.GivenName, liveUser.FullName),
                    new(ClaimTypes.Role, liveUser.Role),
                    new(AuthClaimTypes.PasswordStamp, AuthClaimTypes.ComputePasswordStamp(liveUser.PasswordHash))
                };

                var updatedIdentity = new ClaimsIdentity(updatedClaims, CookieAuthenticationDefaults.AuthenticationScheme);
                context.ReplacePrincipal(new ClaimsPrincipal(updatedIdentity));
                context.ShouldRenew = true;
            }
        };

        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode =
                    StatusCodes.Status401Unauthorized;

                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };

        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode =
                    StatusCodes.Status403Forbidden;

                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });

// =========================================================
// BUILD APPLICATION
// =========================================================

var app = builder.Build();

if (multiInstanceOptions.Enabled && string.IsNullOrWhiteSpace(multiInstanceOptions.KeyEncryptionCertificatePath))
{
    app.Logger.LogWarning(
        "MultiInstance mode is enabled without KeyEncryptionCertificatePath. Configure an X.509 certificate before production scale-out so DataProtection keys in dbo.DataProtectionKeys are encrypted at rest.");
}

// =========================================================
// HTTP PIPELINE
// =========================================================

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Cấu hình Localization: Hỗ trợ tiếng Việt với dấu phân cách thập phân chuẩn để model binder luôn đọc đúng số
var defaultCulture = new System.Globalization.CultureInfo("vi-VN");
defaultCulture.NumberFormat.NumberDecimalSeparator = ".";
defaultCulture.NumberFormat.NumberGroupSeparator = ",";

var supportedCultures = new[] { defaultCulture, System.Globalization.CultureInfo.InvariantCulture, new System.Globalization.CultureInfo("en-US") };

var localizationOptions = new RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(defaultCulture),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
};

app.UseRequestLocalization(localizationOptions);

app.UseHttpsRedirection();

// Security Headers Middleware (with per-request CSP script nonce)
app.Use(async (context, next) =>
{
    var cspNonce = context.GetOrCreateCspNonce();
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=()";
    context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin-allow-popups";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    context.Response.Headers["Content-Security-Policy"] =
        $"default-src 'self'; script-src 'self' 'nonce-{cspNonce}' 'report-sample'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'self'; form-action 'self'";
    await next();
});

// Correlation ID middleware for end-to-end request traceability
app.UseMiddleware<SupplierSelectionDSS.Infrastructure.Middleware.CorrelationIdMiddleware>();

// Response Compression (Brotli/Gzip)
app.UseResponseCompression();

// Bắt và chuyển hướng toàn bộ các HTTP status code không có body (400-599) sang Error view, chống màn hình trắng
app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");

// Chỉ áp dụng StatusCodePages cho GET và HEAD giao diện để render view chống màn hình trắng.
// Các request non-GET/HEAD, /health*, /api* giữ nguyên response gốc (JSON/status code như 503, 401, 403).
app.Use(async (context, next) =>
{
    if ((!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        || context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>();
        if (feature != null)
        {
            feature.Enabled = false;
        }
    }
    await next();
});

// Chặn tuyệt đối mọi truy cập trực tiếp tới file báo cáo hoặc khóa bảo vệ qua static webroot TRƯỚC UseStaticFiles
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/reports", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/keys", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/app_data", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // Static files requested with ?v= (asp-append-version cache buster)
        if (ctx.Context.Request.Query.ContainsKey("v"))
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        }
        else
        {
            // Direct assets (fonts, images, etc.) cache for 7 days
            ctx.Context.Response.Headers.CacheControl = "public, max-age=604800";
        }
    }
});

app.UseRouting();

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// =========================================================
// ROUTING & ENDPOINTS
// =========================================================

var readinessHealthOptions = new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy] = StatusCodes.Status200OK,
        [Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
        [Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    },
    ResponseWriter = SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe.WriteHealthResponseAsync
};

app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe.WriteLivenessResponseAsync
});
app.MapHealthChecks("/health", readinessHealthOptions);
app.MapHealthChecks("/health/ready", readinessHealthOptions);

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

// Expose Program for WebApplicationFactory integration testing
public partial class Program { }
