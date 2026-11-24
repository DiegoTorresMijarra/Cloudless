---
id: 0385
titulo: Configurar Destinos de export LocalDisk del PC y del servidor por aprobación con la tool configure_replication
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0037]
depende_de: [0291, 0300, 0304, 0361, 0375, 0384]
estado: pendiente
---

## Contexto
Registrar discos o cambiar el alcance o el perfil va por `configure_replication` con aprobación humana (ADR-0024; operación `replication.configure` reservada por E8). En la revisión del PR #22 (U2, resuelve Q128) vale también para Destinos del servidor de alcance parcial. Ver [mcp.md §14.3](../../docs/modules/mcp.md#143-configure_replication) y [approvals.md §15](../../docs/modules/approvals.md#15-ampliaciones-de-e10).

## Alcance
- `IApprovalOperation` `replication.configure` (`ApprovalOnly`, `RequiresReauthentication = true`) con `register`, `update` y `unregister` sobre Destinos de PCs del dueño y, si el dueño es superadmin, del servidor de alcance parcial.
- `PrepareAsync` con el principal de la IA (Dispositivo del dueño o dueño superadmin, candidato, raíces nuevas y actuales en su alcance y legibles sin bases; «servidor completo» → `invalid_profile` con `full_server_not_allowed_for_ai`); `DescribeAsync`, `FingerprintAsync`; `ExecuteAsync` con el aprobador en su Sesión `Pwa`.
- Si la operación añadiera el volcado: la aprobación exige además una prueba `export_dump` (campo `extraReauthProofs` de la petición de aprobar, aditivo en Approvals). Inalcanzable con la regla anterior; se prueba con una operación de prueba.
- Tool `configure_replication`; el test de 0291 la encuentra solo con camino de aprobación.
- Resumen con «El disco quedará sin cifrar» y «La IA que lo pide podrá lanzar este export»; nombre propuesto por la IA en `aiText`.

## Fuera de alcance
- Destinos de servidor completo (nunca por MCP).

## Criterios de aceptación
```gherkin
Escenario: registrar un disco del PC por aprobación
  Dado un Token de IA de "ana" con alcance "Fotos"
  Cuando pide configure_replication register del volumen USB-ANA con la raíz "Fotos"
  Entonces recibe approval_required y "ana" ve la solicitud con el aviso de export sin cifrar

Escenario: registrar un disco del servidor
  Dado un Token de IA del superadmin con alcance "Familia"
  Cuando pide register de un candidato del servidor con la raíz "Familia" y el superadmin lo aprueba con su contraseña
  Entonces se crea el Destino del servidor con el superadmin como autor y approvalId en la auditoría

Escenario: permiso denegado, servidor completo
  Cuando la IA pide un Destino del servidor con alcance "servidor completo"
  Entonces la solicitud se rechaza al pedirla con invalid_profile full_server_not_allowed_for_ai

Escenario: permiso denegado, sin contraseña
  Cuando el dueño aprueba sin prueba
  Entonces 403 reauthentication_required y la solicitud sigue Pending

Escenario: permiso denegado, raíz fuera del alcance
  Cuando la IA pide una raíz que no está en su alcance
  Entonces la solicitud se rechaza al pedirla con node_not_found

Escenario: error, el candidato desaparece
  Dado que el volumen ya no está informado al aprobar
  Entonces la solicitud acaba Failed(candidate_not_found)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Preparación, descripción, huella y ejecución; prueba `export_dump` adicional con una operación de prueba |
| Contrato MCP | Solicitud y aprobación de extremo a extremo |

## Notas de diseño
- La lista cerrada de 0304 no cambia; `extraReauthProofs` es aditivo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
