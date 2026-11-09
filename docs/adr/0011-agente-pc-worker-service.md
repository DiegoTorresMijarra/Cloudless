# ADR-0011: Agente PC — .NET Worker Service

- Estado: Sustituido por [ADR-0031](0031-agente-pc-como-proceso-del-usuario.md)
- Fecha: 2026-11-04

## Contexto y problema
El backup de carpetas del PC (Windows y Linux) debe ejecutarse sin la UI abierta; la PWA no tiene acceso al disco.

## Decisión
- Un binario .NET 10 Worker Service con `UseWindowsService()` y `UseSystemd()`.
- Reutiliza `DeviceCloud.Client` (protocolo, manifiestos, cliente tus) y `DeviceCloud.Contracts`.
- Detección de cambios: escaneo programado como fuente de verdad + `FileSystemWatcher` como acelerador.
- Índice local en SQLite.
- Configuración por **pull** desde el servidor (jobs editados en la PWA); el agente no abre puertos. Vinculación con código mostrado en la PWA.
- También ejecuta el **export a disco externo conectado al PC** ([ADR-0019](0019-export-disco-externo.md)) y puede leer la carpeta local de iCloud para Windows como un origen más.
- Empaquetado: MSI/winget en Windows; `.deb`/`.rpm` + unidad systemd en Linux.

## Consecuencias
- Positivas: comparte código con el servidor; robusto ante reinicios.
- Negativas: instaladores por plataforma; permisos de servicio (en Windows, cuenta de servicio con acceso a las carpetas del usuario).
