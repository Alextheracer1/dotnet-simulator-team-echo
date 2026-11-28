# ==========================================
# Build & Publish Stage (.NET 10 SDK)
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy NuGet configuration
COPY nuget.config ./

# Copy csproj files for optimal Docker layer caching
COPY WeatherSimulator/WeatherSimulator.csproj WeatherSimulator/
COPY TeamShared/TeamShared.csproj TeamShared/
COPY TeamConsoleShared/TeamConsoleShared.csproj TeamConsoleShared/

# Restore dependencies
RUN dotnet restore WeatherSimulator/WeatherSimulator.csproj

# Copy source code for the referenced projects (including Data/wetterdaten_salzburg.csv)
COPY WeatherSimulator/ WeatherSimulator/
COPY TeamShared/ TeamShared/
COPY TeamConsoleShared/ TeamConsoleShared/

# Build and publish the application in Release mode
WORKDIR /src/WeatherSimulator
RUN dotnet publish WeatherSimulator.csproj -c Release -o /app/publish /p:UseAppHost=false --no-restore

# ==========================================
# Runtime Stage (.NET 10 ASP.NET Core Runtime)
# ==========================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Copy published application from build stage
COPY --from=build /app/publish .

# Standard environment variables
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    ASPNETCORE_URLS=http://+:5005 \
    SIMULATION_MASTER_HOST=simulations-master \
    SIMULATION_MASTER_PORT=1510

# Expose Weather Minimal API HTTP port
EXPOSE 5005

# Start WeatherSimulator
ENTRYPOINT ["dotnet", "WeatherSimulator.dll"]
