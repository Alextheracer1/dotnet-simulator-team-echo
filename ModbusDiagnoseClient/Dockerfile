# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY ModbusDiagnoseClient/ModbusDiagnoseClient.csproj ModbusDiagnoseClient/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/

# Restore dependencies
RUN dotnet restore ModbusDiagnoseClient/ModbusDiagnoseClient.csproj

# Copy source code for the referenced projects
COPY ModbusDiagnoseClient/ ModbusDiagnoseClient/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/

# Build and publish the application in Release mode
WORKDIR /src/ModbusDiagnoseClient
RUN dotnet publish ModbusDiagnoseClient.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

# Copy published application from build stage
COPY --from=build /app/publish .

ENV DOTNET_RUNNING_IN_CONTAINER=true

# Start Modbus Diagnose Client (interactive CLI)
ENTRYPOINT ["dotnet", "ModbusDiagnoseClient.dll"]
