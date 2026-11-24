# ADR-0003: Stack — .NET 10 + Angular PWA + Capacitor + Worker Service

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
Se necesita un cliente para Android, Windows y Linux, un panel de administración y un backend .NET. El planteamiento inicial era Blazor, pero .NET MAUI no soporta Linux de forma oficial, y una única UI web reutilizable en todas las plataformas es más sencilla de mantener.

## Opciones consideradas
1. Blazor Hybrid (MAUI) + Photino en Linux.
2. **Angular PWA + Capacitor (Android) + agente .NET headless (PC).**
3. Apps nativas por plataforma.

## Decisión
- **Backend**: .NET 10 LTS, ASP.NET Core (Minimal APIs), EF Core.
- **Frontal**: PWA Angular (última versión estable), servida por el servidor y también instalable. El panel de administración se muestra según el rol.
- **Android**: la misma app Angular empaquetada con Capacitor 8 + plugin nativo Kotlin para el motor de backup ([ADR-0010](0010-agente-android-capacitor.md)).
- **PC (Windows/Linux)**: agente .NET Worker Service headless, configurado desde la PWA ([ADR-0011](0011-agente-pc-worker-service.md)).
- **Blazor queda fuera del proyecto.**

## Consecuencias
- Positivas: una sola base de UI; el backup del PC reutiliza el código .NET; sin dependencia de MAUI en Linux.
- Negativas: dos lenguajes en clientes (TypeScript y Kotlin) además de C#; una PWA no puede hacer backup por sí sola, por eso existen los agentes.
