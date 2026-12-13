using System.Security.Cryptography;
using System.Threading.RateLimiting;
using CloudDrive.Api;
using CloudDrive.Api.Identity;
using CloudDrive.Api.Validation;
using CloudDrive.Infrastructure;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((_, log) => log.MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning).WriteTo.Console().Enrich.FromLogContext());
builder.Services.AddCloudDrive(builder.Configuration);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddRequestValidators();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.RespectNullableAnnotations = true;
    o.SerializerOptions.RespectRequiredConstructorParameters = true;
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.Name = "cd-antiforgery"; o.Cookie.SameSite = SameSiteMode.Strict; });
var keyDirectory = builder.Configuration["App:KeyDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, ".keys");
Directory.CreateDirectory(keyDirectory);
builder.Services.AddDataProtection().SetApplicationName("CloudDrive").PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
var keyFile = Path.Combine(keyDirectory, "jwt.pem");
if (!File.Exists(keyFile))
{
    if (!builder.Environment.IsDevelopment()) throw new InvalidOperationException("Provision a private RSA signing key in App:KeyDirectory/jwt.pem before production startup.");
    using var generated = RSA.Create(3072); File.WriteAllText(keyFile, generated.ExportRSAPrivateKeyPem());
}
var rsa = RSA.Create(); rsa.ImportFromPem(File.ReadAllText(keyFile));
var signingKey = new RsaSecurityKey(rsa) { KeyId = Convert.ToHexString(SHA256.HashData(rsa.ExportRSAPublicKey()))[..16] };
builder.Services.AddSingleton(new SigningCredentialsProvider(signingKey));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new()
    {
        ValidateIssuer = true, ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "CloudDrive",
        ValidateAudience = true, ValidAudience = builder.Configuration["Jwt:Audience"] ?? "CloudDrive.Client",
        ValidateIssuerSigningKey = true, IssuerSigningKey = signingKey, ValidateLifetime = true,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.FromSeconds(15), NameClaimType = "sub", RoleClaimType = "role"
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/hubs/notifications") && ctx.Request.Query.TryGetValue("access_token", out var token)) ctx.Token = token;
            return Task.CompletedTask;
        },
        OnTokenValidated = async ctx =>
        {
            var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            if (!Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var user) ||
                !Guid.TryParse(ctx.Principal?.FindFirst("sid")?.Value, out var family) ||
                !long.TryParse(ctx.Principal?.FindFirst("ver")?.Value, out var revision) ||
                !await db.Families.AnyAsync(f => f.Id == family && f.UserId == user && !f.Revoked && f.AbsoluteExpiry > DateTimeOffset.UtcNow, ctx.HttpContext.RequestAborted) ||
                !await db.Users.AnyAsync(u => u.Id == user && !u.Disabled && u.AuthRevision == revision, ctx.HttpContext.RequestAborted)) ctx.Fail("Session revoked.");
        }
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new() { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("api", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.User.FindFirst("sub")?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new() { PermitLimit = 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.AddSignalR().AddStackExchangeRedis(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379");
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, SubjectUserIdProvider>();
builder.Services.AddHostedService<NotificationRelay>();
builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService("CloudDrive.Api"))
    .WithTracing(t => t.AddAspNetCoreInstrumentation(o => o.Filter = context => !context.Request.Path.StartsWithSegments("/hubs"))
        .AddHttpClientInstrumentation().AddOtlpExporter());
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(builder.Configuration["App:PublicOrigin"] ?? "http://localhost:8080").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (http, next) =>
{
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers.CacheControl = "no-store";
    if (!app.Environment.IsDevelopment()) http.Response.Headers.StrictTransportSecurity = "max-age=31536000; includeSubDomains";
    await next();
});
app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
app.MapOpenApi().RequireAuthorization();
app.MapAuth(); app.MapWorkspace();
app.MapHub<NotificationHub>("/hubs/notifications", o => o.CloseOnAuthenticationExpiration = true).RequireAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }));
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken ct) => await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503));
app.Run();

public partial class Program;

sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception error, CancellationToken ct)
    {
        if (error is OperationCanceledException && http.RequestAborted.IsCancellationRequested) return false;
        var (status, code, message) = error switch
        {
            CloudDrive.Domain.Common.RuleException rule => (rule.Status, rule.Code, rule.Message),
            Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException => (400, "csrf_invalid", "Refresh the page and retry this request."),
            DbUpdateConcurrencyException => (412, "revision_conflict", "The resource changed; reload before retrying."),
            DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: "23505" } } => (409, "name_conflict", "An item with that name or key already exists."),
            BadHttpRequestException => (400, "invalid_request", "The request could not be read."),
            _ => (500, "internal_error", "The operation failed. Retry or contact support with the trace ID.")
        };
        if (status >= 500) logger.LogError(error, "Request failed with trace {TraceId}", http.TraceIdentifier);
        await Results.Problem(statusCode: status, title: code.Replace('_', ' '), detail: message,
            extensions: new Dictionary<string, object?> { ["code"] = code, ["traceId"] = http.TraceIdentifier }).ExecuteAsync(http);
        return true;
    }
}
