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
- **Componente de redacción común** (auditoría de coherencia del 2026-11-24, hallazgo I2), en el Host y aplicado a logs y trazas:
  - **Secretos por prefijo**: cualquier valor de un atributo de traza, de un campo de log estructurado o de un mensaje que contenga un secreto con prefijo `dc_ak_`, `dc_ai_`, `dc_rp_` o `dc_cs_` se sustituye por `<prefijo>[REDACTED]`. La lista de prefijos es una constante del Host que amplían los issues que crean un prefijo nuevo (0030, 0303 y 0308).
  - **URL de las llamadas salientes**: en las trazas de `HttpClient`, `url.full` se reduce a `esquema://host:puerto` y se eliminan `url.path`, `url.query` y la ruta del nombre del *span*. Vale para **todas** las llamadas salientes, porque la URL de un webhook es un secreto ([ADR-0038](../../docs/adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md)) y la de un objeto S3 lleva nombres del almacén.
  - **Logs de `IHttpClientFactory`**: se silencian las categorías `System.Net.Http.HttpClient.*`, que escriben la URI completa de cada petición; quien necesite registrar una llamada saliente usa el host de destino.
  - Las rutas de entrada con un secreto en la propia ruta (`/api/content/{ticket}`, [storage.md §12.4](../../docs/modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)) se registran con la plantilla de ruta, no con el valor.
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

Escenario: secretos con prefijo redactados
  Dado un log y un atributo de traza que contienen "dc_ai_AbC123" y "dc_rp_XyZ789"
  Cuando se exportan
  Entonces aparecen como "dc_ai_[REDACTED]" y "dc_rp_[REDACTED]"

Escenario: URL saliente reducida al host
  Dado el exportador de trazas en memoria y una llamada de HttpClient a "https://ntfy.example.org/mi-tema-secreto?auth=abc"
  Cuando se registra la traza de la llamada
  Entonces url.full es "https://ntfy.example.org:443" y ningún atributo ni log contiene "mi-tema-secreto" ni "auth=abc"

Escenario: endpoint de métricas no expuesto sin habilitarlo
  Dado el Host con la configuración por defecto
  Cuando se solicita /metrics
  Entonces responde 404
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | `WebApplicationFactory<Program>` con exportador en memoria: trazas, readiness 200/503, ausencia de datos sensibles, /metrics 404, redacción por prefijo y de `url.full` en una llamada `HttpClient` real contra un servidor local |
| Unidad | Componente de redacción: cada prefijo, valores dentro de cadenas más largas, URL con usuario, ruta y consulta |
| Arquitectura | El Host sigue siendo la única raíz de composición; ningún módulo referencia paquetes de OpenTelemetry |

## Notas de diseño
- Configuración en `appsettings.json`, sección `Observability`. Decisión local: formato JSON de logs con el proveedor de consola de .NET, sin añadir Serilog.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
