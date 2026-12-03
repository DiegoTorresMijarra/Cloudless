---
id: 0414
titulo: Gestionar vínculos de réplica por Espacio o carpeta con modo, pauta y volcado
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0044, ADR-0042, ADR-0025]
depende_de: [0412]
estado: pendiente
---

## Contexto
Decisiones del usuario: vínculos por Espacio o carpeta con pauta por vínculo (diaria por defecto); con servidor completo, el volcado cifrado, cuya configuración exige reautenticación `export_dump`. Ver [replication-s3.md §4](../../docs/modules/replication-s3.md#4-reglas-de-configuración).

## Alcance
- `AddBinding`, `UpdateBinding`, `RemoveBinding`, `PauseBinding`, `ResumeBinding` y sus rutas `…/bindings`.
- Validación de la raíz con `IStorageQueries` (Nodo `Active`, tipo admitido, sin anidar con otra raíz del Destino); servidor completo exclusivo; `IncludeDbDump` solo con servidor completo y con prueba `export_dump` al activarlo.
- Pauta `Interval` (por defecto `DefaultBindingIntervalHours`, 24) o `Cron` con zona.
- Un Destino `ReadOnly` no admite vínculos activos (`409 target_read_only`); en sus vínculos `Detached` solo se permite quitarlos (sin efecto en el proveedor: lo de un Destino en solo lectura nunca va a la papelera remota).
- Quitar un vínculo: sus Nodos y Versiones se marcarán `out_of_scope` en la papelera remota en la siguiente Ejecución de mantenimiento del Destino (0418); con Ejecución activa → `export_run_active`.
- Reacción a `SpaceDeleted` y `NodePurged`: el vínculo cuya raíz desaparece se quita (con el mismo efecto).
- Auditoría `replication.replica.binding.*`.

## Fuera de alcance
- Disparos (0421). MCP (0436).

## Criterios de aceptación
```gherkin
Escenario: vínculo diario por defecto
  Dado un Destino S3 Active
  Cuando el superadmin vincula la carpeta /Familia/Fotos sin pauta
  Entonces el vínculo queda Active con Interval de 24 horas y modo Current

Escenario: volcado con contraseña
  Dado un Destino sin vínculos
  Cuando se añade un vínculo de servidor completo con volcado y una prueba export_dump
  Entonces se crea y se audita con reauthenticated = true

Escenario: volcado sin contraseña
  Cuando se añade el mismo vínculo sin prueba
  Entonces 403 reauthentication_required

Escenario: raíces anidadas
  Dado un vínculo de /Familia
  Cuando se añade otro de /Familia/Fotos al mismo Destino
  Entonces 400 invalid_binding (nested)

Escenario: permiso denegado
  Dado un usuario con admin sobre /Familia
  Cuando añade un vínculo
  Entonces 403 superadmin_required

Escenario: Destino en solo lectura
  Dado un Destino ReadOnly
  Cuando el superadmin añade un vínculo
  Entonces 409 target_read_only

Escenario: raíz purgada
  Dado un vínculo de /Viejo
  Cuando Storage publica NodePurged de /Viejo
  Entonces el vínculo se quita y su contenido se marcará fuera de alcance
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Reglas, permisos y reautenticación |
| Integración | Rutas y eventos de Storage con PostgreSQL |

## Notas de diseño
- Un vínculo pausado no se ejecuta ni retiene Blobs.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
