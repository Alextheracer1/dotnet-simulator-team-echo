# ==============================================================================
# Multi-stage Dockerfile for Simulations-Master (.NET 10.0)
# Energy Twin 2026 - Team Echo
# ==============================================================================

# Stage 1: Build & Publish
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration and project files for layer caching
COPY ["nuget.config", "./"]
COPY ["Simulations-Master/Simulations-Master.csproj", "Simulations-Master/"]
COPY ["TeamShared/TeamShared.csproj", "TeamShared/"]
COPY ["TeamConsoleShared/TeamConsoleShared.csproj", "TeamConsoleShared/"]
COPY ["TeamRabbitMQShared/TeamRabbitMQShared.csproj", "TeamRabbitMQShared/"]

# Restore dependencies
RUN dotnet restore "Simulations-Master/Simulations-Master.csproj"

# Copy remaining source code
COPY ["Simulations-Master/", "Simulations-Master/"]
COPY ["TeamShared/", "TeamShared/"]
COPY ["TeamConsoleShared/", "TeamConsoleShared/"]
COPY ["TeamRabbitMQShared/", "TeamRabbitMQShared/"]

# Build and publish in Release mode
WORKDIR "/src/Simulations-Master"
RUN dotnet publish "Simulations-Master.csproj" -c Release -o /app/publish /p:UseAppHost=false --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

# Container environment defaults
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    SIMULATION_MASTER_PORT=1510 \
    SIMULATION_MASTER_TIME_STEP=1s \
    SIMULATION_MASTER_AUTO_START=true

# Copy published application artifacts
COPY --from=build /app/publish .

# Expose TCP simulation barrier server port
EXPOSE 1510

# Start Simulations-Master
ENTRYPOINT ["dotnet", "Simulations-Master.dll"]
