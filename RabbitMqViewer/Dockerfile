# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY RabbitMqViewer/RabbitMqViewer.csproj RabbitMqViewer/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/

# Restore dependencies
RUN dotnet restore RabbitMqViewer/RabbitMqViewer.csproj

# Copy source code for the referenced projects
COPY RabbitMqViewer/ RabbitMqViewer/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/

# Build and publish the application in Release mode
WORKDIR /src/RabbitMqViewer
RUN dotnet publish RabbitMqViewer.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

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
    RABBITMQ_PASS=guest

# Start RabbitMQ Live Telemetry Viewer
ENTRYPOINT ["dotnet", "RabbitMqViewer.dll"]
