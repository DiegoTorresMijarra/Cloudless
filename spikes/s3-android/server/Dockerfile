# Spike S3 (issue 0005). The runtime image only; the server is published on the host first (no restore inside Docker):
#   dotnet publish spikes/s3-android/server -c Release -o spikes/s3-android/server/publish
#   docker build -t s3-tus-server spikes/s3-android/server
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY publish/ .
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 SPIKE_DATA=/data
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "S3.TusServer.dll"]
