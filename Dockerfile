FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY RAG.Knowledge.AI.csproj ./
RUN dotnet restore RAG.Knowledge.AI.csproj
COPY . ./
RUN dotnet publish RAG.Knowledge.AI.csproj -c Release -o /app --no-restore

FROM runtime
COPY --from=build /app ./
# Qdrant + opencode.exe are expected to be reachable; override via env:
# Qdrant__BaseUrl=http://qdrant:6333 OPENCODE_CLI_PATH=/usr/local/bin/opencode OpenCode__CliPath=...
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "RAG.Knowledge.AI.dll"]
