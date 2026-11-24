# ADR-0018: Exposición de red configurable (LAN / VPN / proxy)

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Decisión
Tres perfiles de despliegue documentados con `docker compose`:
1. **LAN**: el servidor escucha en la red local; TLS con certificado local (CA propia o mkcert) para que la PWA sea instalable y funcionen los service workers.
2. **VPN**: Tailscale/WireGuard en el host; el servidor solo escucha en la interfaz VPN y en la LAN. Recomendado por defecto.
3. **Internet**: proxy inverso (Caddy/Traefik) con TLS automático y dominio propio; rate limiting y bloqueo por intentos fallidos.

La app no depende del perfil: la URL pública se configura y los clientes la guardan al vincularse (pueden tener una URL LAN y otra remota).

## Consecuencias
- Positivas: seguridad acorde a la exposición.
- Negativas: certificados en modo LAN son incómodos (hay que documentarlo bien).
