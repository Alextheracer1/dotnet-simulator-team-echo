# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj TelemetryPersistenceWorker/
COPY TeamInfluxDbShared/TeamInfluxDbShared.csproj TeamInfluxDbShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/
COPY TeamShared/TeamShared.csproj TeamShared/

# Restore dependencies
RUN dotnet restore TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj

# Copy source code for the referenced projects
COPY TelemetryPersistenceWorker/ TelemetryPersistenceWorker/
COPY TeamInfluxDbShared/ TeamInfluxDbShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/
COPY TeamShared/ TeamShared/

# Build and publish the application in Release mode
WORKDIR /src/TelemetryPersistenceWorker
RUN dotnet publish TelemetryPersistenceWorker.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

# Copy published application from build stage
COPY --from=build /app/publish .

# Standard environment variables
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    RABBITMQ_HOST=rabbitmq \
    RABBITMQ_PORT=5672 \
    RABBITMQ_USER=guest \
    RABBITMQ_PASS=guest \
    INFLUXDB_URL=http://influxdb:8086 \
    INFLUXDB_ORG=dotnet \
    INFLUXDB_BUCKET=sensordata \
    INFLUXDB_TOKEN=energytwin-dev-token-2026

# Start Telemetry Persistence Worker
ENTRYPOINT ["dotnet", "TelemetryPersistenceWorker.dll"]
