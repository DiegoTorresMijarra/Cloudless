#!/usr/bin/env bash
# Setup script para el entorno cloud de Claude Code (pegar en el campo "Setup script" del entorno).
# Se ejecuta antes de que arranque Claude Code y el resultado se cachea si termina en ~5 minutos.
# Lo que se deja en disco (SDKs, paquetes globales, imágenes Docker) se conserva entre sesiones;
# los procesos en marcha no.
set -euo pipefail

# --- .NET 10 SDK (no viene preinstalado) ---
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -q '^10\.'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/local/dotnet
  ln -sf /usr/local/dotnet/dotnet /usr/local/bin/dotnet
fi
cat > /etc/profile.d/dotnet.sh <<'EOF'
export DOTNET_ROOT=/usr/local/dotnet
export PATH="$PATH:/usr/local/dotnet:$HOME/.dotnet/tools"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
EOF
dotnet --info | head -n 5

# --- Angular CLI (Node 22 ya viene preinstalado) ---
npm install -g @angular/cli >/dev/null
ng version --skip-confirmation >/dev/null 2>&1 || true

# --- Imágenes Docker para Testcontainers y los spikes (no bloqueante) ---
# Motores S3 fijados por digest (decisión del usuario, 2026-12-01); el spike 0002 los revisará.
# Deben coincidir con deploy/docker-compose.yml y tests/Contracts/Engines/S3EngineContainer.cs.
IMAGES=(
  "postgres:17-alpine"
  "chrislusf/seaweedfs@sha256:7ca46aeae2f223b37e5d91593c17ab37738eec6df6ab69b48a0487f7643342b9"
  "rustfs/rustfs@sha256:ee717072290bec9b11abfc0365f8310b00df1cd9b3639943edae47bdef05044a"
)
if ! docker info >/dev/null 2>&1; then
  (dockerd >/tmp/dockerd.log 2>&1 &) || true
  for _ in $(seq 1 20); do docker info >/dev/null 2>&1 && break; sleep 1; done
fi
if docker info >/dev/null 2>&1; then
  for img in "${IMAGES[@]}"; do
    docker pull "$img" || echo "AVISO: no se pudo descargar $img"
  done
else
  echo "AVISO: Docker no disponible durante el setup; las imágenes se descargarán en la sesión."
fi

echo "Setup completado."
