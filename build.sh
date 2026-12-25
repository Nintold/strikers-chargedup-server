#!/bin/sh
# Builds both packages into "out" with the official .NET 10 SDK image. Needs only Docker:   sh build.sh
#   out/Strikers-Chargedup-Server-VERSION-Docker     for a rented server, start it there with "docker compose up -d --build"
#   out/Strikers-Chargedup-Server-VERSION-Windows    one exe for Windows, nothing to install
set -e; cd "$(dirname "$0")"; V=1.0.0; N=out/Strikers-Chargedup-Server-$V
rm -rf out; mkdir -p out "$N-Docker" "$N-Windows/IPv6"
docker run --rm -v "$PWD:/repo:ro" -v "$PWD/out:/out" -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 sh -c '
  set -e; mkdir /b; cp -r /repo/src /repo/Strikers-Server.csproj /b/; cd /b
  dotnet publish -c Release -o /out/linux -p:UseAppHost=false; rm -rf obj bin
  dotnet publish -c Release -r win-x64 -p:AssemblyName=Strikers-Chargedup-Server --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/win
  chown -R '"$(id -u):$(id -g)"' /out/linux /out/win'
cp docker/compose.yaml docker/compose.ipv6.yaml docker/Dockerfile docker/Caddyfile "$N-Docker/"; cp docker/env.example "$N-Docker/.env"; mv out/linux "$N-Docker/programm"
cp docs/LIESMICH-VPS.txt "$N-Docker/"; cp docs/LIESMICH.txt "$N-Docker/LIESMICH-Bedienung.txt"; cp LICENSE "$N-Docker/LICENSE.txt"
cp out/win/Strikers-Chargedup-Server.exe docs/LIESMICH.txt docs/LIZENZ-dotnet.txt "$N-Windows/"; cp LICENSE "$N-Windows/LICENSE.txt"; rm -r out/win
cp docs/LIESMICH-IPv6.txt "$N-Windows/IPv6/"; if [ -e bridge/Strikers-Bruecke.exe ]; then cp bridge/Strikers-Bruecke.exe "$N-Windows/IPv6/"; else echo "note: bridge/Strikers-Bruecke.exe is not built (bridge/build.cmd on Windows)"; fi
echo "done:"; ls -d out/*
