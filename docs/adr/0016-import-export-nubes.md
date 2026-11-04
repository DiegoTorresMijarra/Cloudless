# ADR-0016: Import/export — Takeout, Apple, Drive, OneDrive

- Estado: Propuesto
- Fecha: 2026-11-04

## Contexto y problema
Se quiere importar desde y exportar a las principales nubes. Google Fotos ya no permite leer la biblioteca completa por API (solo el Picker manual, desde marzo de 2025), y Apple no ofrece API pública.

## Decisión
Módulo **Migration** con puertos `IImportSource` e `IExportSink`; las operaciones son trabajos largos con progreso, reanudables e idempotentes por hash.

| Origen/destino | Mecanismo | Fase |
|---|---|---|
| Google Fotos | **Importador de Takeout**: ZIPs subidos o dejados en una carpeta vigilada; empareja cada foto con su JSON (aunque estén en ZIPs distintos) y restaura fecha, ubicación y álbumes como carpetas. Exportaciones programadas de Takeout + carpeta vigilada como automatización | MVP+1 |
| Google Drive | API de Drive (import y export) | Posterior |
| OneDrive | Microsoft Graph (import y export) | Posterior |
| Apple | (1) importar la exportación de privacy.apple.com; (2) el agente PC lee la carpeta local de iCloud para Windows | MVP+1 |
| iCloud vía rclone | Adaptador experimental (requiere credenciales Apple + 2FA, sin Protección Avanzada de Datos) | Experimental |
| Export genérico | ZIP o árbol legible de un subárbol para llevar a otra nube | Con [ADR-0019](0019-export-disco-externo.md) |

## Consecuencias
- Positivas: vías oficiales y estables; reutiliza el pipeline de ingesta (dedupe por hash).
- Negativas: Takeout no es totalmente automatizable (la descarga la inicia el usuario); hay que manejar ZIPs muy grandes en streaming.
