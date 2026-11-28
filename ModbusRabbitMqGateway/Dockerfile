# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY ModbusRabbitMqGateway/ModbusRabbitMqGateway.csproj ModbusRabbitMqGateway/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/
COPY TeamRabbitMQShared/TeamRabbitMQShared.csproj TeamRabbitMQShared/

# Restore dependencies
RUN dotnet restore ModbusRabbitMqGateway/ModbusRabbitMqGateway.csproj

# Copy source code for the referenced projects
COPY ModbusRabbitMqGateway/ ModbusRabbitMqGateway/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/
COPY TeamRabbitMQShared/ TeamRabbitMQShared/

# Build and publish the application in Release mode
WORKDIR /src/ModbusRabbitMqGateway
RUN dotnet publish ModbusRabbitMqGateway.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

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
    CHARGER_MODBUS_HOST=dual-port-charger \
    CHARGER_MODBUS_PORT=1502 \
    BATTERY_MODBUS_HOST=battery \
    BATTERY_MODBUS_PORT=1503 \
    PV_MODBUS_HOST=pv-simulator \
    PV_MODBUS_PORT=1504 \
    WIND_MODBUS_HOST=windturbine-simulator \
    WIND_MODBUS_PORT=1505

# Start Modbus-RabbitMQ Gateway
ENTRYPOINT ["dotnet", "ModbusRabbitMqGateway.dll"]
