# Build stage: the SDK image is large, so it never ships.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Restore first, from the project file alone, so this layer is cached until dependencies change.
COPY src/PaymentGateway.Api/PaymentGateway.Api.csproj src/PaymentGateway.Api/
RUN dotnet restore src/PaymentGateway.Api/PaymentGateway.Api.csproj

COPY src/ src/
RUN dotnet publish src/PaymentGateway.Api/PaymentGateway.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# Runtime stage: ASP.NET runtime only, no SDK or source code.
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .

# The .NET 8 images include a non-root "app" user, so a compromised process doesn't run as root.
USER $APP_UID
# .NET 8 images listen on 8080 by default.
EXPOSE 8080

ENTRYPOINT ["dotnet", "PaymentGateway.Api.dll"]
