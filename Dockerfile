# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props global.json LedgerFlow.sln ./
COPY src/LedgerFlow.Core/LedgerFlow.Core.csproj src/LedgerFlow.Core/
COPY src/LedgerFlow.Infrastructure/LedgerFlow.Infrastructure.csproj src/LedgerFlow.Infrastructure/
COPY src/LedgerFlow.Api/LedgerFlow.Api.csproj src/LedgerFlow.Api/
COPY tests/LedgerFlow.UnitTests/LedgerFlow.UnitTests.csproj tests/LedgerFlow.UnitTests/
COPY tests/LedgerFlow.IntegrationTests/LedgerFlow.IntegrationTests.csproj tests/LedgerFlow.IntegrationTests/

RUN dotnet restore src/LedgerFlow.Api/LedgerFlow.Api.csproj

COPY src/ src/
RUN dotnet publish src/LedgerFlow.Api/LedgerFlow.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && adduser --disabled-password --gecos "" ledgerflow
USER ledgerflow

COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
ENV ConnectionStrings__Ledger="Data Source=/tmp/ledgerflow.db"
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --retries=5 CMD curl -fsS http://127.0.0.1:8080/health || exit 1
ENTRYPOINT ["dotnet", "LedgerFlow.Api.dll"]
