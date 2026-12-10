using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ChiTieu.Application;

namespace ChiTieu.Api;

internal static class ApiResponses
{
    public static Guid UserId(this HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static string Money(decimal value) => value.ToString("0", CultureInfo.InvariantCulture);
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static IResult Error(int status, string code, string message, string? field = null) =>
        Results.Json(new
        {
            code, message,
            fieldErrors = field is null ? null : new Dictionary<string, string[]> { [field] = [message] }
        }, statusCode: status);
    public static IResult Invalid(string message, string? field = null) => Error(400, "invalid_input", message, field);
    public static IResult Missing() => Error(404, "not_found", "Không tìm thấy dữ liệu.");
    public static IResult Forbidden() => Error(403, "forbidden", "Bạn không có quyền thực hiện thao tác này.");

    public static IResult? CheckRole(string? role, bool ownerOnly = false) => role switch
    {
        null => Missing(),
        "owner" => null,
        _ when !ownerOnly && LedgerRules.CanWrite(role) => null,
        _ => Forbidden()
    };
}
