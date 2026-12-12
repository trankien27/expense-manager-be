# Chi tiêu · Backend

API ASP.NET Core trên .NET 10, dùng EF Core và PostgreSQL.

## Khởi tạo database

1. Tạo hoặc chọn một database PostgreSQL trống, ví dụ `chitieu`.
2. Mở **SQL Editor** trên Neon, chọn đúng branch và database, rồi chạy toàn bộ [script tạo bảng](database/001_initial_schema.sql) bằng role có quyền tạo bảng trong schema `public`.
3. Đặt chuỗi kết nối của database vào `ConnectionStrings__Ledger` cho API.

Nếu dùng `psql`, có thể chạy từ gốc repo sau khi đặt `NEON_DATABASE_URL` bằng URL kết nối direct.

```powershell
psql "$env:NEON_DATABASE_URL" -v ON_ERROR_STOP=1 -f database/001_initial_schema.sql
```

Script khởi tạo dùng một transaction và được chạy một lần trên database trống. Khi thay đổi schema, thêm script SQL theo thứ tự và đồng bộ ánh xạ EF Core trong `src/Infrastructure/LedgerDb.cs`.

Để bật phiên mobile tự làm mới, chạy [script 002](database/002_mobile_refresh_tokens.sql) **một lần sau script 001 và trước khi deploy backend mới**, kể cả khi vừa tạo database trống:

```powershell
psql "$env:NEON_DATABASE_URL" -v ON_ERROR_STOP=1 -f database/002_mobile_refresh_tokens.sql
```

Script tạo bảng chứa bản băm của refresh token. `POST /api/v1/auth/mobile/login` cấp cookie và token; `refresh` xoay token một lần dùng; `logout` thu hồi chuỗi token của thiết bị. Cookie web và các API web hiện có vẫn dùng như trước. Token mobile hết hạn sau 90 ngày không sử dụng.

## Chạy cục bộ

Cần .NET 10 SDK và database PostgreSQL đã khởi tạo. Đặt biến `ConnectionStrings__Ledger` bằng chuỗi kết nối của môi trường phát triển. Chạy các lệnh sau từ thư mục gốc repo backend.

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:PublicWebOrigin = "http://localhost:5173"
dotnet run --project src/Api
```

API nghe tại `http://localhost:5080`. Có thể kiểm tra qua [health check](http://localhost:5080/health/ready).

## Triển khai Fly.io

Khởi tạo schema trên Neon trước, rồi đặt `ConnectionStrings__Ledger`, `DataProtection__Certificate`, `DataProtection__Password` và `PublicWebOrigin` trong Fly Secrets.

```powershell
fly deploy -a <ten-app-fly> -c fly.toml
```

Fly kiểm tra `/health/ready` khi cập nhật API. Frontend trên Netlify dùng origin HTTPS của app Fly.io để gọi API. `fly.toml` đặt `ReverseProxy__TerminatesHttps=true` vì Fly Proxy kết thúc TLS và cấu hình `force_https` chuyển hướng HTTP công khai sang HTTPS.
