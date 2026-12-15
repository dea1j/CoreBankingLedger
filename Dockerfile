# Stage 1: Build & publish
FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
WORKDIR /src

# Copy solution, shared build properties, and project files first for optimal layer caching
COPY CoreBankingLedger.sln Directory.Build.props ./
COPY src/CoreBankingLedger.Domain/CoreBankingLedger.Domain.csproj src/CoreBankingLedger.Domain/
COPY src/CoreBankingLedger.Application/CoreBankingLedger.Application.csproj src/CoreBankingLedger.Application/
COPY src/CoreBankingLedger.Infrastructure/CoreBankingLedger.Infrastructure.csproj src/CoreBankingLedger.Infrastructure/
COPY src/CoreBankingLedger.API/CoreBankingLedger.API.csproj src/CoreBankingLedger.API/

RUN dotnet restore src/CoreBankingLedger.API/CoreBankingLedger.API.csproj

# Copy source code and publish Release output
COPY .editorconfig ./
COPY src/ src/

RUN dotnet publish src/CoreBankingLedger.API/CoreBankingLedger.API.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0

EXPOSE 8080

COPY --from=build /app/publish ./

USER $APP_UID

ENTRYPOINT ["dotnet", "CoreBankingLedger.API.dll"]
