# syntax=docker/dockerfile:1

# ---------- base runtime with a non-root user ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl tar bash poppler-utils tesseract-ocr tesseract-ocr-eng \
    && rm -rf /var/lib/apt/lists/* \
    && (getent group app >/dev/null || groupadd --gid 10001 app) \
    && (id -u app >/dev/null || useradd --uid 10001 --gid app --home-dir /home/app --create-home --shell /bin/bash app) \
    && mkdir -p /home/app/.local/share/opencode /home/app/.config/opencode /home/app/.aspnet /app/App_Data/documents \
    && chown -R app:app /home/app /app

# ---------- OpenCode CLI v2 (native binary, no Node.js required at runtime) ----------
FROM runtime AS opencode
ARG OPENCODE_VERSION=""
USER root
RUN set -eux; \
    if [ -n "$OPENCODE_VERSION" ]; then \
        curl -fsSL https://opencode.ai/v2/install | bash -s -- --version "$OPENCODE_VERSION" --no-modify-path; \
    else \
        curl -fsSL https://opencode.ai/v2/install | bash -s -- --no-modify-path; \
    fi; \
    install -m 0755 /root/.opencode/bin/opencode /usr/local/bin/opencode; \
    rm -rf /root/.opencode; \
    /usr/local/bin/opencode --version
USER app

# ---------- publish the app ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY RAG.Knowledge.AI.csproj ./
RUN dotnet restore RAG.Knowledge.AI.csproj
COPY . ./
RUN dotnet publish RAG.Knowledge.AI.csproj -c Release -o /app/publish --no-restore

# ---------- final image ----------
FROM opencode AS final
COPY --from=build --chown=app:app /app/publish ./

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    HOME=/home/app \
    XDG_DATA_HOME=/home/app/.local/share \
    XDG_CONFIG_HOME=/home/app/.config \
    OpenCode__CliPath=/usr/local/bin/opencode \
    DocumentStore__RootPath=/app/App_Data/documents \
    App__ApiBaseUrl=http://localhost:8080

USER app
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD curl -fsS http://localhost:8080/live >/dev/null || exit 1

ENTRYPOINT ["dotnet", "RAG.Knowledge.AI.dll"]
