FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Domain/ChiTieu.Domain.csproj src/Domain/
COPY src/Application/ChiTieu.Application.csproj src/Application/
COPY src/Infrastructure/ChiTieu.Infrastructure.csproj src/Infrastructure/
COPY src/Api/ChiTieu.Api.csproj src/Api/
RUN dotnet restore src/Api/ChiTieu.Api.csproj
COPY src/ src/
RUN dotnet publish src/Api/ChiTieu.Api.csproj --no-restore -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/ ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
CMD ["dotnet", "ChiTieu.Api.dll"]
