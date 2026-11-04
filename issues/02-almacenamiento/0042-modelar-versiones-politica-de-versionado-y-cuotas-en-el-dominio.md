---
id: 0042
titulo: Modelar Versiones, Versión actual, política de versionado, retención y cuotas en el dominio
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0021, ADR-0013]
depende_de: [0041]
estado: pendiente
---

## Contexto
Completa el dominio de Storage con lo que decide el usuario para E2: Versiones de un `File` con varios Dispositivos (sin fusión ni copias de conflicto), política de versionado por Espacio con override por carpeta heredado, retención que nunca purga la Versión actual, y cuotas de tamaño lógico con aviso al 80 % y bloqueo al 100 %. Ver [storage.md §2.4–§2.6](../../docs/modules/storage.md#24-versiones-y-versión-actual).

## Alcance
- `FileVersion` (`BlobHash`, `Size`, `SourceMTime`, `UploadedAt`, `UploadedBy` como `PrincipalRef`, `DeviceId?`, `IsCurrent`, `SupersededAt?`, `RestoredFromVersionId?`) y `BlobHash` (SHA-256 hexadecimal en minúsculas, validado).
- `VersionHistory`: dado el conjunto de Versiones de un `File` y una Versión entrante, decide `Created` (y cuál es la actual por la clave (`SourceMTime`, `UploadedAt`, `Id`)), `Unchanged` (mismo Blob que la actual, o ya existe una Versión con el mismo (`BlobHash`, `SourceMTime`): idempotencia ante reintentos) o `Superseded` (versionado desactivado y clave menor); con versionado desactivado indica qué Versión se reemplaza. Fija `SupersededAt`.
- Restauración: Versión nueva con el mismo Blob, `SourceMTime = now` y `RestoredFromVersionId`; `version_already_current` si el Blob es el de la actual.
- `VersioningPolicy` (`Enabled`, `MaxVersions?`, `MaxAgeDays?`, rangos de §2.5) y `EffectivePolicyResolver` (override más cercano o política del Espacio, a partir de la cadena de ancestros recibida como parámetro).
- `RetentionEvaluator`: dado el historial y la política efectiva, devuelve las Versiones no actuales que se purgan (posición > `MaxVersions` o `SupersededAt <= now - MaxAgeDays`; todas las no actuales si `Enabled = false`). Nunca la actual.
- `PolicyChange`: indica si una política nueva es más estricta que la anterior (para pedir confirmación en 0059).
- Errores de dominio `invalid_policy`, `version_already_current` y `quota_exceeded`.
- `Quota` y `UsageChange`: comprobación "cabe / no cabe" con **delta neto** en el reemplazo (en el Espacio siempre; en el usuario solo si el autor de la Versión reemplazada es el mismo, si no se resta a su autor y se suma al que sube) y umbrales con `WarnedThreshold` (80/100) según storage.md §2.6: el 100 % se avisa al llenar exactamente la cuota o al rechazar una Versión; bajar del 100 % deja 80 y bajar del 80 % lo limpia.

## Fuera de alcance
- Persistencia (0045). Casos de uso de alta (0055), cuotas (0056), retención (0060).

## Criterios de aceptación
```gherkin
Escenario: la Versión actual es la de mayor SourceMTime aunque llegue antes
  Dado un File con una Versión del Dispositivo "PC" con SourceMTime 10:00
  Cuando llega una Versión del Dispositivo "Móvil" con SourceMTime 09:00 y otro Blob
  Entonces se crean ambas, la actual sigue siendo la de 10:00 y la de 09:00 nace con SupersededAt igual a su UploadedAt

Escenario: empate de SourceMTime
  Dado dos Versiones con el mismo SourceMTime y distinto Blob
  Cuando se evalúa la Versión actual
  Entonces es la de UploadedAt mayor

Escenario: mismo contenido que la actual
  Dado un File cuya Versión actual tiene el Blob H
  Cuando llega una Versión con el Blob H y otro SourceMTime
  Entonces el resultado es Unchanged y no se crea Versión

Escenario: versionado desactivado
  Dado una política con Enabled = false y un File con Versión actual de SourceMTime 10:00
  Cuando llega una Versión de 11:00 y después otra de 08:00
  Entonces la de 11:00 reemplaza a la de 10:00 y la de 08:00 se descarta como Superseded

Escenario: retención nunca purga la actual
  Dado una política con MaxVersions 10 y MaxAgeDays 90 y un File con 15 Versiones, la actual subida hace 400 días
  Cuando se evalúa la retención
  Entonces se purgan las no actuales que exceden 10 o llevan más de 90 días sustituidas, y nunca la actual

Escenario: override heredado
  Dado un Espacio con versionado activado y la carpeta "Fotos" con override Enabled = false
  Cuando se resuelve la política de un File en "Fotos/2026/a.jpg"
  Entonces la política efectiva es la de "Fotos"

Escenario: política inválida
  Dado MaxVersions 0 o MaxAgeDays 5000
  Cuando se construye la VersioningPolicy
  Entonces falla con invalid_policy

Escenario: cuota excedida
  Dado una cuota de 100 bytes con 90 usados
  Cuando se evalúa añadir 20 bytes
  Entonces el resultado es quota_exceeded y el uso no cambia

Escenario: cruce del 80 %
  Dado una cuota de 100 bytes con 70 usados y WarnedThreshold vacío
  Cuando se añaden 15 bytes
  Entonces se informa el cruce del 80 % una sola vez

Escenario: reintento de la misma Versión no actual
  Dado un File con Versión actual de SourceMTime 10:00 y una no actual con Blob H y SourceMTime 09:00
  Cuando vuelve a llegar una Versión con Blob H y SourceMTime 09:00
  Entonces el resultado es Unchanged y no se crea Versión

Escenario: reemplazo con la cuota casi llena
  Dado una cuota de 100 bytes con 95 usados, el versionado desactivado y una Versión actual de 10 bytes
  Cuando llega una Versión nueva de 10 bytes
  Entonces el delta neto es 0, cabe y el uso sigue en 95

Escenario: aviso del 100 % por rechazo
  Dado una cuota de 100 bytes con 95 usados y WarnedThreshold 80
  Cuando se evalúa añadir 10 bytes
  Entonces el resultado es quota_exceeded y se informa el aviso del 100 % una sola vez

Escenario: reemplazo de una Versión de otro autor
  Dado el versionado desactivado y una Versión actual de 10 bytes subida por "pablo"
  Cuando "lucia" sube una Versión nueva de 12 bytes
  Entonces el Espacio suma 2 bytes, el contador de "pablo" resta 10 y el de "lucia" suma 12 (comprobando su cuota)

# Sin principal: el caso de permiso denegado no aplica a este issue.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Propiedades (CsCheck o FsCheck): la Versión actual no depende del orden de llegada; la retención nunca devuelve la actual, deja como mucho `MaxVersions` no actuales y ninguna sustituida hace más de `MaxAgeDays`; el uso nunca supera la cuota tras un "cabe". Tablas de casos de herencia de la política y de `PolicyChange` |

## Notas de diseño
- La edad de retención se cuenta desde `SupersededAt` ([Q40](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); si el usuario decide contarla desde `UploadedAt`, solo cambia `RetentionEvaluator`.
- Descartar la Versión `Superseded` con versionado desactivado es decisión local (storage.md §2.5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
