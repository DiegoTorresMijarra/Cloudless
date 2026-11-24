---
id: 0108
titulo: Definir los DTOs versionados del protocolo y negociar la versión
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0011, ADR-0031, ADR-0012, ADR-0013]
depende_de: [0028, 0106, 0107]
estado: pendiente
---

## Contexto
Decisión del usuario: E4 especifica los DTOs versionados del protocolo en `Shared/DeviceCloud.Contracts` (solo los que consumen los clientes .NET, [Q9](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); cada petición lleva `DeviceCloud-Protocol: 1`; el servidor admite la versión actual y la anterior y, si no, responde `426 protocol_unsupported` con la mínima; el hash viaja como `sha256:<hex>`. Ver [protocolo-backup.md §2](../../docs/modules/protocolo-backup.md#2-versionado) y §7.

## Alcance
- DTOs de protocolo-backup.md §7 en `DeviceCloud.Contracts.Backup.V1` (records, `System.Text.Json`, *camelCase*, enumeraciones en *snake_case*), con `ContentHash` (parseo y formato estrictos de `sha256:<64 hex en minúsculas>`), `ProtocolErrorCodes` y las constantes de resultado de entrada (`unchanged`, `link`, `upload`, `accepted`, `ignored_keep_mode`, `ignored_conflicts_with_file`; sin `conflicting_entries`, revisión del PR #9, R4), `TusMetadataKeys` y `ProtocolHeaders`.
- Filtro de versión en `DeviceCloud.Api`, **solo para las peticiones de una Sesión `Device`**, en `/api/backup/device/*`, `/api/backup/runs/*`, `/api/uploads/*` y `/uploads` (salvo `OPTIONS`): sin cabecera o con una versión no admitida → `426 protocol_unsupported` con `{code, minimum, current}`, `DeviceCloud-Protocol-Min`, `DeviceCloud-Protocol-Max` y `Upgrade`.
- `GET /api/backup/protocol` (Sesión `Device`, sin cabecera de versión): versiones admitidas y límites de `IBackupSettings` e `IIngestSettings`.
- Política `DeviceSession` (Sesión `Device`; si no, `403 device_session_required`).
- Test de arquitectura: `Shared/DeviceCloud.Contracts` no referencia ningún proyecto de servidor.

## Fuera de alcance
- Endpoints del protocolo (0110 en adelante). `DeviceCloud.Client` (E6).

## Criterios de aceptación
```gherkin
Escenario: negociar la versión
  Dado un Dispositivo vinculado con su Sesión Device
  Cuando llama a GET /api/backup/protocol sin la cabecera DeviceCloud-Protocol
  Entonces responde 200 con current 1, minimum 1 y los límites (batchMaxEntries 1000, maxPatchBytes 64 MiB)

Escenario: error, versión no admitida
  Dado el mismo Dispositivo
  Cuando llama con DeviceCloud-Protocol: 7 a un endpoint de prueba bajo /api/backup/device/ que registra el harness
  Entonces responde 426 protocol_unsupported con minimum 1 y las cabeceras DeviceCloud-Protocol-Min y -Max

Escenario: error, sin cabecera de versión
  Dado el mismo Dispositivo
  Cuando llama a ese endpoint de prueba sin DeviceCloud-Protocol
  Entonces responde 426 protocol_unsupported

Escenario: una Sesión Pwa no necesita la cabecera de versión
  Dado un usuario con su Sesión Pwa y una subida interactiva registrada
  Cuando crea el recurso en /uploads y consulta /api/uploads/{uploadId} sin DeviceCloud-Protocol
  Entonces el filtro de versión no actúa y no recibe 426

Escenario: hash del protocolo
  Dado los valores "sha256:9F86…" (mayúsculas), "md5:…" y "sha256:" con 63 dígitos
  Cuando se parsean con ContentHash
  Entonces los tres se rechazan como invalid_hash y "sha256:" con 64 dígitos en minúsculas se acepta

Escenario: permiso denegado a una sesión que no es de Dispositivo
  Dado "lucia" con una Sesión Pwa
  Cuando llama a GET /api/backup/protocol
  Entonces responde 403 device_session_required y se audita backup.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | `ContentHash` (tabla de casos y propiedad de ida y vuelta) |
| Integración | Filtro de versión y `GET /api/backup/protocol` con `WebApplicationFactory`; serialización de los DTOs (ejemplos de protocolo-backup.md como *golden files*) |
| Arquitectura | `Shared/DeviceCloud.Contracts` sin referencias de servidor |

## Notas de diseño
- Ausencia de cabecera = versión no admitida (decisión local).
- **Nota de cambio (auditoría de coherencia, 2026-11-24, hallazgo I4)**: el filtro se aplica solo a las Sesiones `Device`. Antes cubría `/api/uploads/*` y `/uploads` para cualquier principal y habría bloqueado la subida interactiva de la PWA, que no envía `DeviceCloud-Protocol` ([ingest.md §12.4](../../docs/modules/ingest.md), 0147). Se evalúa después de la autenticación; una petición anónima recibe `401` antes que `426`.
- Hoy solo existe la versión 1; la política de compatibilidad está en protocolo-backup.md §2.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
