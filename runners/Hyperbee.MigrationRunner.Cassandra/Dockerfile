#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app

# SDK 11 is needed to restore: the projects also target net11.0. The image ships net10.0 (LTS).
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
# Disable Nerdbank.GitVersioning inside Docker builds
ENV NBGV_DisableVersioning=true

WORKDIR /
COPY ["nuget.config", "/nuget.config"]
COPY ["Directory.Packages.props", "/Directory.Packages.props"]
COPY ["Directory.Build.props", "/Directory.Build.props"]

WORKDIR /src
COPY ["runners/Hyperbee.MigrationRunner.Cassandra/Hyperbee.MigrationRunner.Cassandra.csproj", "runners/Hyperbee.MigrationRunner.Cassandra/"]
COPY ["src/Hyperbee.Migrations.Providers.Cassandra/Hyperbee.Migrations.Providers.Cassandra.csproj", "src/Hyperbee.Migrations.Providers.Cassandra/"]
COPY ["src/Hyperbee.Migrations.Providers.Cassandra.Squash/Hyperbee.Migrations.Providers.Cassandra.Squash.csproj", "src/Hyperbee.Migrations.Providers.Cassandra.Squash/"]
COPY ["src/Hyperbee.Migrations/Hyperbee.Migrations.csproj", "src/Hyperbee.Migrations/"]

COPY ["runners/samples/Hyperbee.Migrations.Cassandra.Samples/Hyperbee.Migrations.Cassandra.Samples.csproj", "runners/samples/Hyperbee.Migrations.Cassandra.Samples/"]

RUN dotnet restore "./runners/Hyperbee.MigrationRunner.Cassandra/Hyperbee.MigrationRunner.Cassandra.csproj"
RUN dotnet restore "./runners/samples/Hyperbee.Migrations.Cassandra.Samples/Hyperbee.Migrations.Cassandra.Samples.csproj"

COPY . .

WORKDIR "/src/runners/Hyperbee.MigrationRunner.Cassandra"
RUN dotnet build "./Hyperbee.MigrationRunner.Cassandra.csproj" -c $BUILD_CONFIGURATION -f net10.0 -o /app/build

WORKDIR "/src/runners/samples/Hyperbee.Migrations.Cassandra.Samples"
RUN dotnet build "./Hyperbee.Migrations.Cassandra.Samples.csproj" -c $BUILD_CONFIGURATION -f net10.0 -o /app/sample_build


FROM build AS publish
ARG BUILD_CONFIGURATION=Release

WORKDIR "/src/runners/Hyperbee.MigrationRunner.Cassandra"
RUN dotnet publish "./Hyperbee.MigrationRunner.Cassandra.csproj" -c $BUILD_CONFIGURATION -f net10.0 -o /app/publish /p:UseAppHost=false
WORKDIR "/src/runners/samples/Hyperbee.Migrations.Cassandra.Samples"
RUN dotnet publish "./Hyperbee.Migrations.Cassandra.Samples.csproj" -c $BUILD_CONFIGURATION -f net10.0 -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Hyperbee.MigrationRunner.Cassandra.dll"]
