using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace CloudDrive.Api.Identity;

public static class AuthEndpoints
{
    public const string Cookie = "cd-refresh";
    public static Guid UserId(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);
    public static void MapAuth(this WebApplication app)
    {
        var auth = app.MapGroup("/api/v1/auth").RequireRateLimiting("auth");
        auth.MapGet("/csrf", (HttpContext http, IAntiforgery antiforgery) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { token = antiforgery.GetAndStoreTokens(http).RequestToken });
        });
        auth.MapPost("/register", async (RegisterRequest request, UserManager<AppUser> users,
            AppDbContext db, IConfiguration config, EmailSender mail, CancellationToken ct) =>
        {
            if (await users.FindByEmailAsync(request.Email) != null) return Results.Accepted(value: new { message = "Check your email to verify your account." });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var user = new AppUser { Id = Guid.CreateVersion7(), UserName = request.Email, Email = request.Email, DisplayName = request.DisplayName.Trim() };
            var result = await users.CreateAsync(user, request.Password);
            if (!result.Succeeded) throw new RuleException("registration_invalid", string.Join(" ", result.Errors.Select(x => x.Description)), 400);
            await users.AddToRoleAsync(user, "User");
            var drive = new Drive { OwnerId = user.Id }; db.Drives.Add(drive);
            db.Entries.Add(new() { DriveId = drive.Id, Kind = EntryKind.Folder, Name = "My Drive", NormalizedName = "MY DRIVE" });
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            mail.Enqueue(user.Email!, "Verify your CloudDrive account", $"{config["App:PublicOrigin"]}/confirm?userId={user.Id}&token={Uri.EscapeDataString(token)}");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Accepted(value: new { message = "Check your email to verify your account." });
        })
            .AddEndpointFilter<AntiforgeryEndpointFilter>()
            .WithRequestValidation<RegisterRequest>();
        auth.MapPost("/email-confirmations", async (ConfirmRequest request, UserManager<AppUser> users) =>
        {
            var user = await users.FindByIdAsync(request.UserId.ToString());
            if (user == null || !(await users.ConfirmEmailAsync(user, request.Token)).Succeeded)
                throw new RuleException("invalid_confirmation", "This confirmation link is invalid or expired.", 400);
            return Results.NoContent();
        })
            .WithRequestValidation<ConfirmRequest>();
        auth.MapPost("/login", async (LoginRequest request, HttpContext http, UserManager<AppUser> users,
            AppDbContext db, SigningCredentialsProvider signing, IConfiguration config, CancellationToken ct) =>
        {
            var user = await users.FindByEmailAsync(request.Email);
            if (user == null || user.Disabled || await users.IsLockedOutAsync(user) || !await users.CheckPasswordAsync(user, request.Password))
            {
                if (user != null) await users.AccessFailedAsync(user);
                throw new RuleException("invalid_credentials", "The email or password is incorrect, or the account is unavailable.", 401);
            }
            if (!user.EmailConfirmed) throw new RuleException("email_unverified", "Verify your email before signing in.", 403);
            await users.ResetAccessFailedCountAsync(user);
            var family = new SessionFamily { UserId = user.Id }; db.Families.Add(family);
            var refresh = CreateRefresh(family.Id); db.RefreshSessions.Add(refresh.Row);
            await db.SaveChangesAsync(ct); SetCookie(http, refresh.Raw, config);
            return Results.Ok(Token(user, family.Id, signing.Key, config, await users.GetRolesAsync(user)));
        })
            .AddEndpointFilter<AntiforgeryEndpointFilter>()
            .WithRequestValidation<LoginRequest>();
        auth.MapPost("/refresh", async (HttpContext http, AppDbContext db, UserManager<AppUser> users, SigningCredentialsProvider signing, IConfiguration config, CancellationToken ct) =>
        {
            var raw = http.Request.Cookies[Cookie] ?? ""; var hash = WorkspaceStore.TokenHash(raw);
            var row = await db.RefreshSessions.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
            if (row == null) throw new RuleException("invalid_session", "Sign in again.", 401);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var family = await db.Families.FromSqlInterpolated($"SELECT * FROM families WHERE \"Id\" = {row.FamilyId} FOR UPDATE").SingleAsync(ct);
            row = await db.RefreshSessions.SingleAsync(x => x.Id == row.Id, ct);
            var user = await db.Users.SingleAsync(x => x.Id == family.UserId, ct);
            if (family.Revoked || family.AbsoluteExpiry <= DateTimeOffset.UtcNow || row.Consumed || row.ExpiresAt <= DateTimeOffset.UtcNow || user.Disabled)
            {
                family.Revoked = true; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                http.Response.Cookies.Delete(Cookie); throw new RuleException("invalid_session", "Sign in again.", 401);
            }
            row.Consumed = true;
            var next = CreateRefresh(family.Id); if (next.Row.ExpiresAt > family.AbsoluteExpiry) next.Row.ExpiresAt = family.AbsoluteExpiry;
            db.RefreshSessions.Add(next.Row); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            SetCookie(http, next.Raw, config); return Results.Ok(Token(user, family.Id, signing.Key, config, await users.GetRolesAsync(user)));
        })
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        auth.MapPost("/logout", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var hash = WorkspaceStore.TokenHash(http.Request.Cookies[Cookie] ?? "");
            var row = await db.RefreshSessions.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
            if (row != null) await db.Families.Where(x => x.Id == row.FamilyId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), ct);
            http.Response.Cookies.Delete(Cookie); return Results.NoContent();
        })
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        auth.MapPost("/logout-all", async (ClaimsPrincipal actor, AppDbContext db, CancellationToken ct) =>
        {
            var id = actor.UserId(); await db.Families.Where(x => x.UserId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), ct);
            await db.Users.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AuthRevision, x => x.AuthRevision + 1), ct);
            return Results.NoContent();
        }).RequireAuthorization();
        auth.MapPost("/password/forgot", async (EmailRequest request, UserManager<AppUser> users, EmailSender mail, IConfiguration config, AppDbContext db, CancellationToken ct) =>
        {
            var user = await users.FindByEmailAsync(request.Email);
            if (user != null && !user.Disabled)
            {
                var token = await users.GeneratePasswordResetTokenAsync(user);
                mail.Enqueue(request.Email, "Reset your CloudDrive password", $"{config["App:PublicOrigin"]}/reset?email={Uri.EscapeDataString(request.Email)}&token={Uri.EscapeDataString(token)}");
                await db.SaveChangesAsync(ct);
            }
            return Results.Accepted(value: new { message = "If that account exists, a recovery email is on its way." });
        })
            .WithRequestValidation<EmailRequest>();
        auth.MapPost("/password/reset", async (ResetRequest request, UserManager<AppUser> users, AppDbContext db, CancellationToken ct) =>
        {
            var user = await users.FindByEmailAsync(request.Email);
            if (user == null) throw new RuleException("invalid_reset", "This recovery request is invalid.", 400);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await users.ResetPasswordAsync(user, request.Token, request.Password);
            if (!result.Succeeded) throw new RuleException("invalid_reset", "This recovery request is invalid or the password does not meet the policy.", 400);
            user.AuthRevision++;
            await db.Families.Where(x => x.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.NoContent();
        })
            .WithRequestValidation<ResetRequest>();
        app.MapGet("/api/v1/users/me", async (ClaimsPrincipal actor, AppDbContext db, CancellationToken ct) =>
            await db.Users.Where(x => x.Id == actor.UserId()).Select(x => new { x.Id, x.DisplayName, x.Email, x.Theme }).SingleAsync(ct)).RequireAuthorization();
        app.MapPatch("/api/v1/users/me", async (ProfileRequest request, ClaimsPrincipal actor, AppDbContext db, CancellationToken ct) =>
        {
            await db.Users.Where(x => x.Id == actor.UserId()).ExecuteUpdateAsync(s => s.SetProperty(x => x.DisplayName, request.DisplayName.Trim()).SetProperty(x => x.Theme, request.Theme), ct);
            return Results.NoContent();
        }).RequireAuthorization()
            .WithRequestValidation<ProfileRequest>();
    }
    private static (string Raw, RefreshSession Row) CreateRefresh(Guid family)
    {
        var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return (raw, new() { FamilyId = family, TokenHash = WorkspaceStore.TokenHash(raw) });
    }
    private static void SetCookie(HttpContext http, string value, IConfiguration config) => http.Response.Cookies.Append(Cookie, value,
        new CookieOptions { HttpOnly = true, Secure = !config.GetValue<bool>("App:AllowHttpDevelopment"), SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromDays(7) });
    private static object Token(AppUser user, Guid family, SecurityKey key, IConfiguration config, IEnumerable<string> roles)
    {
        var expires = DateTime.UtcNow.AddMinutes(5);
        var jwt = new JwtSecurityToken(config["Jwt:Issuer"], config["Jwt:Audience"],
            new Claim[] { new("sub", user.Id.ToString()), new("sid", family.ToString()), new("ver", user.AuthRevision.ToString()) }.Concat(roles.Select(role => new Claim("role", role))),
            expires: expires, signingCredentials: new(key, SecurityAlgorithms.RsaSha256));
        return new { accessToken = new JwtSecurityTokenHandler().WriteToken(jwt), expiresAt = expires, user = new { user.Id, user.DisplayName } };
    }
}
