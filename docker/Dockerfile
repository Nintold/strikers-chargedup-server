# .NET 10 von Microsoft, wird bis November 2028 mit Updates versorgt
FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN install -d -o 10001 -m 700 /data
COPY --chmod=755 programm/ /app/
ENV HOME=/tmp DOTNET_EnableDiagnostics=0
USER 10001
VOLUME /data
# umask: die Dateien mit Passwort und Spielerdaten darf nur dieser Benutzer lesen
CMD ["sh", "-c", "umask 077; exec dotnet /app/Strikers-Server.dll -data /data/Strikers-Server.dat"]
