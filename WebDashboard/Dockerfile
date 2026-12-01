# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY WebDashboard/WebDashboard.csproj WebDashboard/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/

# Restore dependencies
RUN dotnet restore WebDashboard/WebDashboard.csproj

# Copy source code for referenced projects
COPY WebDashboard/ WebDashboard/
COPY TeamShared/ TeamShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/

# Build and publish in Release mode
WORKDIR /src/WebDashboard
RUN dotnet publish WebDashboard.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 ASP.NET Core Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV DOTNET_RUNNING_IN_CONTAINER=true \
    ASPNETCORE_URLS=http://+:8080 \
    RABBITMQ_HOST=rabbitmq \
    RABBITMQ_PORT=5672 \
    SIMULATION_MASTER_HOST=simulations-master \
    SIMULATION_MASTER_PORT=1510 \
    WEATHER_SIMULATOR_URL=http://weather-simulator:5005 \
    DOCKER_SOCKET_PATH=/var/run/docker.sock

COPY --from=build /app/publish .

EXPOSE 8080

ENTRYPOINT ["dotnet", "WebDashboard.dll"]
