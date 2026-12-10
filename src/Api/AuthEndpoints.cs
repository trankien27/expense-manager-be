using ChiTieu.Application;
using ChiTieu.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace ChiTieu.Api;

internal static class AuthEndpoints
{
    public static void MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");
        auth.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken }));
        auth.MapPost("/register", Register).RequireRateLimiting("auth");
        auth.MapPost("/login", Login).RequireRateLimiting("auth");
        auth.MapPost("/logout", async (SignInManager<LedgerUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();
        auth.MapGet("/me", async (HttpContext http, UserManager<LedgerUser> users) =>
            await users.GetUserAsync(http.User) is { } user
                ? Results.Ok(Profile(user))
                : ApiResponses.Error(401, "signed_out", "Vui lòng đăng nhập.")).RequireAuthorization();
    }

    private static async Task<IResult> Register(RegisterInput input, UserManager<LedgerUser> users)
    {
        if (!LedgerRules.TryUsername(input.Username, out var username))
            return ApiResponses.Invalid("Tên đăng nhập gồm 3–50 ký tự a–z, số, dấu chấm, gạch ngang hoặc gạch dưới.", "username");
        if (!LedgerRules.ValidName(input.DisplayName))
            return ApiResponses.Invalid("Nhập tên hiển thị dài tối đa 100 ký tự.", "displayName");
        if (input.Password?.Length is not (>= 10 and <= 128))
            return ApiResponses.Invalid("Mật khẩu cần từ 10 đến 128 ký tự.", "password");
        var user = new LedgerUser { Id = Guid.NewGuid(), UserName = username, DisplayName = input.DisplayName!.Trim() };
        var result = await users.CreateAsync(user, input.Password);
        if (result.Succeeded)
            return Results.Json(Profile(user), statusCode: 201);
        return result.Errors.Any(error => error.Code == "DuplicateUserName")
            ? ApiResponses.Error(409, "username_exists", "Tên đăng nhập đã được sử dụng.", "username")
            : ApiResponses.Invalid("Không thể tạo tài khoản với thông tin này.");
    }

    private static async Task<IResult> Login(LoginInput input, SignInManager<LedgerUser> signIn)
    {
        if (!LedgerRules.TryUsername(input.Username, out var username) || input.Password?.Length is not (> 0 and <= 128))
            return ApiResponses.Invalid("Nhập tên đăng nhập và mật khẩu.");
        var result = await signIn.PasswordSignInAsync(username, input.Password, isPersistent: true, lockoutOnFailure: true);
        return result.Succeeded
            ? Results.NoContent()
            : ApiResponses.Error(401, "login_failed", "Tên đăng nhập hoặc mật khẩu không đúng.");
    }

    private static object Profile(LedgerUser user) => new { user.Id, username = user.UserName, user.DisplayName };

    private sealed record RegisterInput(string? Username, string? DisplayName, string? Password);
    private sealed record LoginInput(string? Username, string? Password);
}
