---
id: 0361
titulo: Registrar, editar y dar de baja Destinos del servidor con aviso de export en claro y reautenticación para el volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0025, ADR-0042, ADR-0029]
depende_de: [0138, 0350, 0358, 0360]
estado: pendiente
---

## Contexto
Decisión del usuario: el superadmin registra y lanza el export a discos conectados al servidor y el export completo con volcado; sus bases solo valen en Sesión `Pwa`. Ver [replication.md §6 y §9.2](../../docs/modules/replication.md#6-casos-de-uso).

## Alcance
- `ListServerDiskCandidates`, `RegisterServerTarget`, `UpdateTarget`, `UnregisterTarget`, `DisableTarget`/`EnableTarget`, `AdoptDisk` y `ListExportTargets` para la ubicación servidor, con sus rutas de `/api/exports/*`.
- Escritura atómica del marcador y del manifiesto vacío; sustitución de un marcador `Unknown`/`Stale` solo con confirmación.
- `acknowledgePlaintext` obligatorio; reautenticación `export_dump` al registrar con volcado, activarlo o adoptar un disco con volcado.
- Valores por defecto desde los ajustes de negocio nuevos (`Replication:Export:*`, aportados con `ISettingCatalogContribution`).
- Rutas cerradas a la Sesión `Device` (`403 session_kind_not_allowed`) y a Tokens y Sesiones `OAuthClient` (`403 interactive_session_required`); auditoría `replication.target.*`.

## Fuera de alcance
- Destinos del PC (0375), PWA (0389).

## Criterios de aceptación
```gherkin
Escenario: alta con volcado
  Dado el superadmin en su Sesión Pwa con una prueba export_dump válida para el candidato
  Cuando registra el candidato con servidor completo, Versiones todas, volcado y acknowledgePlaintext
  Entonces el Destino queda Active, el marcador está en el disco y se audita con reauthenticated = true

Escenario: volcado sin contraseña
  Cuando el superadmin registra con volcado sin reauthProof
  Entonces 403 reauthentication_required y no se escribe nada en el disco

Escenario: permiso denegado, admin
  Dada "marta" admin en su Sesión Pwa
  Cuando pide los candidatos del servidor
  Entonces 403 superadmin_required

Escenario: permiso denegado, Token del superadmin
  Cuando un Token del superadmin pide POST /api/exports/targets
  Entonces 403 interactive_session_required

Escenario: sin aviso aceptado
  Cuando se registra sin acknowledgePlaintext
  Entonces 400 plaintext_not_acknowledged

Escenario: error, disco ya registrado
  Dado un candidato con el marcador Valid de otro Destino
  Cuando se registra
  Entonces 409 disk_already_registered

Escenario: baja sin tocar el disco
  Cuando se da de baja un Destino sin Ejecución activa
  Entonces pasa a Retired, el disco no cambia y su marcador queda Stale en la siguiente detección
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticación, aviso, edición con `If-Match` |
| Integración | Rutas con un `tmpfs` como disco y PostgreSQL |

## Notas de diseño
- Los Destinos del servidor son de la instancia: cualquier superadmin los gestiona.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
