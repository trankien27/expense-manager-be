using System.Data.Common;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using ChiTieu.Api;
using ChiTieu.Application;
using ChiTieu.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Ledger");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Set ConnectionStrings__Ledger to a PostgreSQL connection string.");

var database = PostgresConnection.Parse(connectionString);
builder.Services.AddDbContext<LedgerDb>(options => options.UseNpgsql(database));
builder.Services.AddScoped<ITransactionStore, TransactionStore>();
builder.Services.AddScoped<TransactionWriter>();
builder.Services.AddIdentity<LedgerUser, IdentityRole<Guid>>(options =>
{
    options.Password.RequiredLength = 10;
    options.Password.RequireDigit = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Lockout.MaxFailedAccessAttempts = 8;
}).AddEntityFrameworkStores<LedgerDb>();

var secureCookies = !builder.Environment.IsDevelopment();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = secureCookies ? "__Host-ChiTieu" : "ChiTieu";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-Token";
    options.Cookie.Name = secureCookies ? "__Host-ChiTieuCsrf" : "ChiTieuCsrf";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
});
var protection = builder.Services.AddDataProtection().SetApplicationName("ChiTieu")
    .PersistKeysToDbContext<LedgerDb>();
var certificate = builder.Configuration["DataProtection:Certificate"];
if (!string.IsNullOrWhiteSpace(certificate))
    protection.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12(
        Convert.FromBase64String(certificate), builder.Configuration["DataProtection:Password"]));
else if (secureCookies)
    throw new InvalidOperationException("Set DataProtection__Certificate for production.");

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddAuthorization();
var app = builder.Build();

// Fly Proxy terminates HTTPS before forwarding requests to Kestrel.
if (secureCookies && app.Configuration.GetValue<bool>("ReverseProxy:TerminatesHttps"))
{
    app.Use((context, next) =>
    {
        context.Request.Scheme = "https";
        return next(context);
    });
}

app.UseExceptionHandler(handler => handler.Run(context => ApiResponses.Error(
    500, "server_error", "Có lỗi khi xử lý. Vui lòng thử lại.").ExecuteAsync(context)));
app.UseStatusCodePages(context => ApiResponses.Error(context.HttpContext.Response.StatusCode,
    "http_error", context.HttpContext.Response.StatusCode switch
    {
        401 => "Vui lòng đăng nhập.",
        429 => "Bạn thao tác quá nhanh. Vui lòng thử lại sau.",
        _ => "Không thể xử lý yêu cầu."
    }).ExecuteAsync(context.HttpContext));
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Netlify-CDN-Cache-Control"] = "no-store";
    }
    await next();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") &&
        context.Request.Method is "POST" or "PATCH" or "PUT" or "DELETE")
    {
        try
        {
            await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            await ApiResponses.Error(400, "csrf_invalid", "Phiên biểu mẫu đã hết hạn.").ExecuteAsync(context);
            return;
        }
    }
    await next();
});

app.MapGet("/health/ready", async (LedgerDb db, CancellationToken ct) =>
{
    try
    {
        var schemaReady = await db.Database.SqlQueryRaw<bool>("""
            SELECT (to_regclass('public.users') IS NOT NULL
                AND to_regclass('public.funds') IS NOT NULL
                AND to_regclass('public.transactions') IS NOT NULL
                AND to_regclass('public.mobile_refresh_tokens') IS NOT NULL
                AND to_regclass('public.data_protection_keys') IS NOT NULL) AS "Value"
            """).SingleAsync(ct);
        return schemaReady ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503);
    }
    catch (DbException)
    {
        return Results.StatusCode(503);
    }
});
var api = app.MapGroup("/api/v1");
api.MapAuth();
api.MapMobileAuth();
api.MapFunds();
api.MapLedger();
app.Run();
