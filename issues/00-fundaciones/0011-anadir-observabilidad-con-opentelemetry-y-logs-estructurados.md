---
id: 0011
titulo: Añadir observabilidad al Host con OpenTelemetry y logs estructurados
epica: E0 Fundaciones
tipo: chore
tamaño: M
adrs: [ADR-0002, ADR-0003, ADR-0018]
depende_de: []
estado: pendiente
---

## Contexto
E0 incluye observabilidad (handoff). El Host (`src/Server/DeviceCloud.Host`) solo expone `/health`. Antes de que lleguen los casos de uso hace falta una base común de trazas, métricas y logs para diagnosticar un servidor doméstico sin infraestructura de monitorización.

## Alcance
- Registro de OpenTelemetry en el Host: trazas de ASP.NET Core y HttpClient, métricas de runtime y de ASP.NET Core. Exportador OTLP opcional (apagado por defecto) y exportador a consola en desarrollo. Los paquetes se añaden a `Directory.Packages.props` (CPM).
- Logs estructurados con `ILogger` y formato JSON a consola en producción; nivel configurable; correlación con `TraceId`.
- Convención de enriquecimiento de logs: identificador de petición y, cuando exista autenticación (E1), principal. No se registran tokens, contraseñas, hashes de contraseña ni contenido de ficheros.
- Endpoints de salud: `/health` (liveness, ya existe) y `/health/ready` (readiness, sin dependencias reales todavía: lista de comprobaciones registrables por los módulos).
- Las métricas no se exponen en un puerto público: se publican solo por OTLP, o por `/metrics` únicamente si se activa y se enlaza a la interfaz configurada (ADR-0018).
- Documentar en el README de `deploy/` cómo activar OTLP.

## Fuera de alcance
- Dashboards, alertas y recolector (Prometheus/Grafana/Loki): quedan fuera por añadir servicios no recogidos en los ADRs (pregunta abierta si se desea).
- Auditoría de negocio (módulo Audit, E3).

## Criterios de aceptación
```gherkin
Escenario: trazas y métricas disponibles
  Dado el Host con OTLP activado apuntando a un colector de prueba
  Cuando se hace una petición a /health
  Entonces el colector recibe una traza de la petición y las métricas de runtime

Escenario: OTLP desactivado por defecto
  Dado el Host sin configuración de OpenTelemetry
  Cuando arranca
  Entonces no intenta conectar con ningún colector y no emite errores de exportación

Escenario: readiness con una comprobación fallida
  Dado una comprobación de readiness registrada que falla
  Cuando se consulta /health/ready
  Entonces responde 503 con el nombre de la comprobación, y /health sigue respondiendo 200

Escenario: datos sensibles en los logs
  Dado una petición con cabecera Authorization y un cuerpo con una contraseña
  Cuando se registran los logs de la petición
  Entonces ni la cabecera ni el cuerpo aparecen en el log

Escenario: endpoint de métricas no expuesto sin habilitarlo
  Dado el Host con la configuración por defecto
  Cuando se solicita /metrics
  Entonces responde 404
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | `WebApplicationFactory<Program>` con exportador en memoria: trazas, readiness 200/503, ausencia de datos sensibles, /metrics 404 |
| Arquitectura | El Host sigue siendo la única raíz de composición; ningún módulo referencia paquetes de OpenTelemetry |

## Notas de diseño
- Configuración en `appsettings.json`, sección `Observability`. Decisión local: formato JSON de logs con el proveedor de consola de .NET, sin añadir Serilog.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
