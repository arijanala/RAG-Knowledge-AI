#!/usr/bin/env bash
# RAG.Knowledge.AI — Ubuntu bootstrap. sudo ./setup-ubuntu.sh
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"; cd "$ROOT"
if [[ ${EUID} -ne 0 ]]; then exec sudo -E bash "$0" "$@"; fi

apt-get update -y
apt-get install -y curl wget git ca-certificates gnupg lsb-release

# .NET 10 SDK
if ! command -v dotnet >/dev/null 2>&1; then
  . /etc/os-release
  curl -fsSL https://packages.microsoft.com/config/ubuntu/${VERSION_ID}/packages-microsoft-prod.deb -o /tmp/p.deb
  dpkg -i /tmp/p.deb || true; apt-get update -y; apt-get install -y dotnet-sdk-10.0
fi

# opencode CLI. Install per OpenCode docs; `opencode auth login`. OPENCODE_CLI_PATH supported.
command -v opencode >/dev/null 2>&1 || echo "opencode not found; install OpenCode CLI + 'opencode auth login', or set OPENCODE_CLI_PATH."

# Docker + Qdrant
if ! command -v docker >/dev/null 2>&1; then
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL https://download.docker.com/linux/ubuntu/gpg | gpg --dearmor -o /etc/apt/keyrings/docker.gpg || true
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.gpg] https://download.docker.com/linux/ubuntu $(. /etc/os-release; echo "$VERSION_CODENAME") stable" > /etc/apt/sources.list.d/docker.list
  apt-get update -y; apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin; systemctl enable --now docker || true
fi
[[ -n "${SUDO_USER:-}" ]] && usermod -aG docker "$SUDO_USER" || true

docker volume create qdrant_storage >/dev/null
docker ps -a --format '{{.Names}}' | grep -qx qdrant && docker start qdrant >/dev/null || \
  # Local development only: bind to loopback; production needs a private network + API key.
  docker run -d --name qdrant -p 127.0.0.1:6333:6333 -v qdrant_storage:/qdrant/storage qdrant/qdrant >/dev/null

dotnet restore RAG.Knowledge.AI.slnx
dotnet build   RAG.Knowledge.AI.slnx -c Release --no-restore
echo "Run: dotnet run --project RAG.Knowledge.AI.csproj --no-build --urls http://localhost:5085"
