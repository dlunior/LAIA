# LAIA Server for the NAS (LAIA World): built from the repository root (docker build -f src/Laia.Server/Dockerfile .)
# Traffic only: no speech engine and no Python. The trained models are fetched from the Windows PC every night.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY assets/ assets/
COPY src/Laia.Common/ src/Laia.Common/
COPY src/Laia.Server/ src/Laia.Server/
ARG VERSION=0.1.0
RUN dotnet publish src/Laia.Server/Laia.Server.csproj -c Release -o /app -p:Version=$VERSION -p:DebugType=none

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV LAIA_DATA=/data
VOLUME /data
# 47801: the control page and LAIA Sim; 47800 (UDP): LAIA Sim finding the server (needs the host network).
EXPOSE 47801/tcp 47800/udp
ENTRYPOINT ["dotnet", "Laia.Server.dll"]
