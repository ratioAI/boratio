# Builds the Boratio server (API, SignalR hub and the Blazor app it serves) into one image.
# Used by compose.yaml; see "Umzug auf den Homeserver" in the README.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/ src/
RUN dotnet publish src/Boratio.Server/Boratio.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# Everything the server keeps lives in /data (mounted from the host). The server is only
# reachable through the proxy in front of it, which does HTTPS.
ENV Urls=http://0.0.0.0:5080 \
    Boratio__DataDir=/data \
    Boratio__BehindProxy=true
EXPOSE 5080
VOLUME /data

ENTRYPOINT ["dotnet", "Boratio.Server.dll"]
