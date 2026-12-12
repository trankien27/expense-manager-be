using System.Security.Cryptography;
using ChiTieu.Application;
using ChiTieu.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ChiTieu.Api;

internal static class MobileAuthEndpoints
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(90);

    public static void MapMobileAuth(this RouteGroupBuilder api)
    {
        var mobile = api.MapGroup("/auth/mobile");
        mobile.MapPost("/login", Login).RequireRateLimiting("auth");
        mobile.MapPost("/enroll", Enroll).RequireAuthorization().RequireRateLimiting("auth");
        mobile.MapPost("/refresh", Refresh).RequireRateLimiting("auth");
        mobile.MapPost("/logout", Logout).RequireRateLimiting("auth");
    }

    private static async Task<IResult> Enroll(HttpContext http, UserManager<LedgerUser> users,
        LedgerDb db, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null) return InvalidRefresh();
        var token = IssueToken(db, user.Id, Guid.NewGuid());
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { refreshToken = token });
    }

    private static async Task<IResult> Login(LoginInput input, UserManager<LedgerUser> users,
        SignInManager<LedgerUser> signIn, LedgerDb db, CancellationToken ct)
    {
        if (!LedgerRules.TryUsername(input.Username, out var username) || input.Password?.Length is not (> 0 and <= 128))
            return ApiResponses.Invalid("Nhập tên đăng nhập và mật khẩu.");
        var user = await users.FindByNameAsync(username);
        if (user is null || !(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded)
            return ApiResponses.Error(401, "login_failed", "Tên đăng nhập hoặc mật khẩu không đúng.");

        var token = IssueToken(db, user.Id, Guid.NewGuid());
        await db.SaveChangesAsync(ct);
        await signIn.SignInAsync(user, isPersistent: true);
        return Results.Ok(new { refreshToken = token });
    }

    private static async Task<IResult> Refresh(TokenInput input, LedgerDb db,
        UserManager<LedgerUser> users, SignInManager<LedgerUser> signIn, CancellationToken ct)
    {
        if (!ValidToken(input.RefreshToken)) return InvalidRefresh();
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var current = await db.MobileRefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(row => row.TokenHash == Hash(input.RefreshToken!), ct);
        if (current is null || current.RevokedAt is not null || current.ExpiresAt <= now)
            return InvalidRefresh();

        // The conditional update makes a refresh token usable only once, even across Machines.
        var changed = await db.MobileRefreshTokens
            .Where(row => row.Id == current.Id && row.RevokedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, now), ct);
        if (changed != 1) return InvalidRefresh();

        var user = await users.FindByIdAsync(current.UserId.ToString());
        if (user is null || await users.IsLockedOutAsync(user)) return InvalidRefresh();
        var next = IssueToken(db, user.Id, current.FamilyId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await signIn.SignInAsync(user, isPersistent: true);
        return Results.Ok(new { refreshToken = next });
    }

    private static async Task<IResult> Logout(TokenInput input, LedgerDb db,
        SignInManager<LedgerUser> signIn, CancellationToken ct)
    {
        if (ValidToken(input.RefreshToken))
        {
            var hash = Hash(input.RefreshToken!);
            var current = await db.MobileRefreshTokens.AsNoTracking()
                .SingleOrDefaultAsync(row => row.TokenHash == hash && row.RevokedAt == null, ct);
            if (current is not null)
                await db.MobileRefreshTokens.Where(row => row.FamilyId == current.FamilyId && row.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, DateTimeOffset.UtcNow), ct);
        }
        await signIn.SignOutAsync();
        return Results.NoContent();
    }

    private static string IssueToken(LedgerDb db, Guid userId, Guid familyId)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.MobileRefreshTokens.Add(new MobileRefreshToken
        {
            Id = Guid.NewGuid(), FamilyId = familyId, UserId = userId, TokenHash = Hash(token),
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.Add(RefreshLifetime),
        });
        return token;
    }

    private static bool ValidToken(string? token) => token is { Length: 64 } && token.All(Uri.IsHexDigit);
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));
    private static IResult InvalidRefresh() => ApiResponses.Error(401, "refresh_invalid", "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.");

    private sealed record LoginInput(string? Username, string? Password);
    private sealed record TokenInput(string? RefreshToken);
}
