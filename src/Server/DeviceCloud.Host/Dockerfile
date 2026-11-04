# Build context: repository root.
#   docker build -f src/Server/DeviceCloud.Host/Dockerfile -t devicecloud-server .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props DeviceCloud.slnx ./
COPY src ./src
RUN dotnet publish src/Server/DeviceCloud.Host/DeviceCloud.Host.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "DeviceCloud.Host.dll"]
