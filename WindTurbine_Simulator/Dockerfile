# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY WindTurbine_Simulator/WindTurbine_Simulator.csproj WindTurbine_Simulator/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/

# Restore dependencies
RUN dotnet restore WindTurbine_Simulator/WindTurbine_Simulator.csproj

# Copy source code for the referenced projects
COPY WindTurbine_Simulator/ WindTurbine_Simulator/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/

# Build and publish the application in Release mode
WORKDIR /src/WindTurbine_Simulator
RUN dotnet publish WindTurbine_Simulator.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

# Copy published application from build stage
COPY --from=build /app/publish .

# Standard environment variables
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    WIND_AUTO_START=true \
    SIMULATION_MASTER_HOST=simulations-master \
    SIMULATION_MASTER_PORT=1510 \
    WEATHER_SIMULATOR_URL=http://weather-simulator:5005 \
    WEATHER_CALLBACK_HOST=windturbine-simulator \
    RABBITMQ_HOST=rabbitmq \
    RABBITMQ_PORT=5672 \
    RABBITMQ_USER=guest \
    RABBITMQ_PASS=guest \
    WIND_MODBUS_PORT=1505 \
    WIND_MODBUS_UNIT_ID=1 \
    SIMULATION_CSV_LOGGING=false

# Expose Modbus TCP Server Port (1505) and Weather Callback Port (6100)
EXPOSE 1505 6100

# Start simulator
ENTRYPOINT ["dotnet", "WindTurbine_Simulator.dll"]

