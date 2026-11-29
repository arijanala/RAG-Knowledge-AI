FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080

# curl is used only by the container health probe.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && adduser --disabled-password --gecos "" app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY RAG.Knowledge.AI.csproj ./
RUN dotnet restore RAG.Knowledge.AI.csproj
COPY . ./
RUN dotnet publish RAG.Knowledge.AI.csproj -c Release -o /app --no-restore

FROM runtime
COPY --from=build /app ./
RUN chown -R app:app /app

# Qdrant and opencode.exe are not installed in this image and must be reachable.
# Override via env: Qdrant__BaseUrl=http://qdrant:6333
#                  OPENCODE_CLI_PATH=/usr/local/bin/opencode OpenCode__CliPath=...
#                  App__ApiBaseUrl=http://localhost:8080
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
USER app
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -fsS http://localhost:8080/live >/dev/null || exit 1
ENTRYPOINT ["dotnet", "RAG.Knowledge.AI.dll"]
