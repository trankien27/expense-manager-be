using Npgsql;

namespace ChiTieu.Infrastructure;

public static class PostgresConnection
{
    public static string Parse(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return value;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            throw new InvalidOperationException("PostgreSQL URL is invalid.");
        var credentials = uri.UserInfo.Split(':', 2);
        if (credentials.Length != 2 || uri.AbsolutePath.Length < 2)
            throw new InvalidOperationException("PostgreSQL URL requires a username, password and database name.");

        var result = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = Uri.UnescapeDataString(credentials[1]),
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
            SslMode = SslMode.VerifyFull
        };
        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = parameter.Split('=', 2);
            if (parts.Length != 2)
                continue;
            if (parts[0] == "channel_binding" && Enum.TryParse<ChannelBinding>(parts[1], true, out var channelBinding))
                result.ChannelBinding = channelBinding;
        }
        return result.ConnectionString;
    }
}
