---
id: 0399
titulo: Modelar el dominio de la réplica S3 (Destino S3, vínculos con pauta, Ejecución de réplica y retenciones)
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0040, ADR-0043, ADR-0044, ADR-0002, ADR-0049]
depende_de: [0349]
estado: pendiente
---

## Contexto
E11 añade el tipo de Destino `S3` sobre el dominio de E10 ([replication.md §18.2–§18.4](../../docs/modules/replication.md#182-modelo-de-datos)). Decisiones del usuario: réplica por vínculo (Espacio o carpeta) con pauta propia, diaria por defecto; cifrado obligatorio con kit confirmado; papelera remota de 30 días; retención de 14 días en el GC.

## Alcance
- `ReplicationTarget` con `Kind = S3`, estados nuevos `PendingKit`, `Reconciling` y `Retiring`, los motivos `remote_taken_over` y `secrets_unreadable`, y `AccessMode` (`ReadWrite` o `ReadOnly`, U5); transiciones de §18.3 (habilitar no sale de `server_restored`, `remote_taken_over` ni `secrets_unreadable`: `target_requires_reconnect`; un `ReadOnly` no tiene vínculos activos ni Ejecuciones de réplica).
- Object Lock: `ObjectLockMode` (`Off`, `Governance`, `Compliance`); con `Compliance`, `RemoteTrashDays + ObjectLockRenewSlack` ≤ `ComplianceMaxRetentionDays` (90), es decir, `RemoteTrashDays` ≤ 83 con `ObjectLockRenewSlack` = 7 (ADR-0049, D4); qué cambios exigen reautenticación (activar, cambiar de modo, subir la papelera con Object Lock activo), U1.
- Relevo: marcador con `registrationId` y `previousRegistrations` (`untilSeq`); regla de aceptación de una confirmación (registro vigente, o anterior con `seq ≤ untilSeq`).
- Espera tras fallos por vínculo (`ConsecutiveFailures`, `RetryNotBefore`) y elección del siguiente vínculo por la antigüedad de su pauta vencida.
- Objeto de valor `S3ConnectionSpec` (perfil, endpoint, región, estilo de direcciones, contenedor del proveedor, prefijo) con las reglas de §18.4, sin secretos y con `ToString` redactado.
- Ajustes del Destino: papelera remota (1–3650), Object Lock, ventana (puede cruzar la medianoche), ancho de banda, verificación, reconciliación.
- `ReplicationBinding` para S3: raíz (Espacio, `Folder`, `DeviceRoot` o servidor completo), modo propio, pauta `Interval` (1–168 h) o `Cron` (cinco campos, zona IANA, una ocurrencia por hora como mucho), `IncludeDbDump` solo con servidor completo, estados `Active`/`Paused`/`Detached`, `ManualRunRequired`, atraso (`max(3 × periodo, 48 h)`).
- `ExportRun` con `Kind = Replicate | Reconcile | RemoteDelete`, `BindingId`, motivos de fin de §18.3.
- `ReplicaBlobHold` por vínculo (con antepasados, nombre y `WasCurrent`), con caducidad y topes, y la regla de cobertura: raíz del vínculo entre los antepasados (o servidor completo) y modo que incluía la Versión; `ReplicaObject` con sus estados (`Live`, `Trashed`, `Purging`, `Missing`) y `PurgeAfter` con Object Lock (máximo de papelera y retención).
- Invariante de E10 «un solo modo por Destino» limitada a `LocalDisk`.

## Fuera de alcance
- Persistencia (0400), cifrado (0403), casos de uso (0412, 0414).

## Criterios de aceptación
```gherkin
Escenario: alta de un Destino S3
  Dado una conexión válida y una papelera remota de 30 días
  Cuando se crea el Destino S3
  Entonces queda PendingKit y no puede abrir Ejecuciones (kit_not_confirmed)

Escenario: kit confirmado
  Dado un Destino PendingKit
  Cuando se confirma el kit
  Entonces pasa a Active

Escenario: habilitar tras restaurar
  Dado un Destino Disabled(server_restored)
  Cuando se intenta habilitar sin reconectar
  Entonces se rechaza con target_requires_reconnect

Escenario: vínculo de servidor completo exclusivo
  Dado un Destino S3 con un vínculo de una carpeta
  Cuando se añade un vínculo de servidor completo
  Entonces se rechaza con invalid_binding (full_server_exclusive)

Escenario: volcado sin servidor completo
  Cuando se crea un vínculo de carpeta con IncludeDbDump
  Entonces se rechaza con invalid_binding (dump_requires_full_server)

Escenario: raíz de tipo File
  Cuando se crea un vínculo cuya raíz es un File
  Entonces se rechaza con invalid_binding (root_kind)

Escenario: pauta por defecto
  Cuando se crea un vínculo sin pauta
  Entonces su pauta es Interval de 24 horas

Escenario: cron demasiado frecuente
  Cuando la pauta es "*/10 * * * *"
  Entonces se rechaza con invalid_schedule

Escenario: Compliance con papelera larga
  Cuando se configura Object Lock Compliance con papelera remota de 120 días
  Entonces se rechaza con invalid_replica_settings (compliance_retention_too_long)

Escenario: Compliance en el límite de la retención total
  Cuando se configura Object Lock Compliance con papelera remota de 83 días y holgura de renovación de 7
  Entonces se acepta
  Y con 84 días se rechaza con invalid_replica_settings (compliance_retention_too_long), porque 84 + 7 supera los 90

Escenario: confirmación de un registro relevado
  Dado un marcador con el registro B vigente y el registro A válido hasta el seq 41
  Cuando se evalúa una confirmación de A con seq 42
  Entonces no se acepta

Escenario: retención fuera del alcance
  Dado un vínculo de /Familia/Fotos en modo Current
  Cuando se purga una Versión no actual de /Familia/Fotos/a.jpg o cualquier Versión de /Familia/Docs/b.pdf
  Entonces ninguna está cubierta por el vínculo

Escenario: espera tras fallos
  Dado un vínculo con tres fallos seguidos
  Cuando se calcula su siguiente Ejecución automática
  Entonces no es antes de 60 minutos después del último fallo

Escenario: solo lectura
  Dado un Destino ReadOnly
  Cuando se intenta añadir un vínculo
  Entonces se rechaza con target_read_only

Escenario: purga con Object Lock
  Dado un objeto con RetainUntil dentro de 40 días y papelera remota de 30
  Cuando se marca para la papelera
  Entonces su PurgeAfter es su RetainUntil
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de estados, reglas de §18.4, pauta y atraso con reloj falso (cambio de hora), `PurgeAfter` con y sin Object Lock, topes de retención |

## Notas de diseño
- Sin dependencias de infraestructura (ADR-0002). La pauta `Cron` reutiliza la validación y el cálculo de ocurrencias de los Destinos programados de E10 (0349); `Interval` cuenta desde el fin de la última Ejecución terminada `Completed` o `CompletedWithErrors` **(decisión local)**.
- Estados y motivos: [replication.md §18.3](../../docs/modules/replication.md#183-estados).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
