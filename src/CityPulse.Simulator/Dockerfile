# Build from the repo root: docker build -f src/CityPulse.Simulator/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/CityPulse.Simulator -c Release -o /app

# aspnet, not runtime: CityPulse.Core uses SignalR, which needs the ASP.NET Core framework
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "CityPulse.Simulator.dll"]
