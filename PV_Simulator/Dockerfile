# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY PV_Simulator/PV_Simulator/PV_Simulator.csproj PV_Simulator/PV_Simulator/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/

# Restore dependencies
RUN dotnet restore PV_Simulator/PV_Simulator/PV_Simulator.csproj

# Copy source code for the referenced projects
COPY PV_Simulator/PV_Simulator/ PV_Simulator/PV_Simulator/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/

# Build and publish the application in Release mode
WORKDIR /src/PV_Simulator/PV_Simulator
RUN dotnet publish PV_Simulator.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

# Copy published application from build stage
COPY --from=build /app/publish .

# Standard environment variables
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    PV_AUTO_START=true \
    PV_NOMINAL_POWER_KWP=10 \
    PV_INVERTER_POWER_KW=8 \
    PV_MODBUS_PORT=1504 \
    SIMULATION_MASTER_HOST=simulations-master \
    SIMULATION_MASTER_PORT=1510 \
    WEATHER_SIMULATOR_URL=http://weather-simulator:5005 \
    WEATHER_CALLBACK_HOST=pv-simulator \
    RABBITMQ_HOST=rabbitmq \
    RABBITMQ_PORT=5672 \
    RABBITMQ_USER=guest \
    RABBITMQ_PASS=guest \
    SIMULATION_CSV_LOGGING=false

# Expose Modbus TCP Server Port (1504) and Weather Callback Port (6000)
EXPOSE 1504 6000

# Start PV Simulator
ENTRYPOINT ["dotnet", "PV_Simulator.dll"]
