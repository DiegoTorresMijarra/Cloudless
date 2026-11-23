---
id: 0385
titulo: Configurar Destinos del PC por aprobación con la tool configure_replication
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0037]
depende_de: [0291, 0300, 0304, 0375, 0384]
estado: pendiente
---

## Contexto
Registrar discos o cambiar el alcance o el perfil va por `configure_replication` con aprobación humana (ADR-0024; operación `replication.configure` reservada por E8). Ver [mcp.md §14.3](../../docs/modules/mcp.md#143-configure_replication) y [approvals.md §15](../../docs/modules/approvals.md#15-ampliaciones-de-e10).

## Alcance
- `IApprovalOperation` `replication.configure` (`ApprovalOnly`, `RequiresReauthentication = true`) con `register`, `update` y `unregister` sobre Destinos de PCs del dueño.
- `PrepareAsync` con el principal de la IA (Dispositivo, candidato, raíces en su alcance y legibles, perfil sin volcado); `DescribeAsync`, `FingerprintAsync`; `ExecuteAsync` con el aprobador.
- Tool `configure_replication`; el test de 0291 la encuentra solo con camino de aprobación.
- Resumen con «El disco quedará sin cifrar» y «La IA que lo pide podrá lanzar este export»; nombre propuesto por la IA en `aiText`.

## Fuera de alcance
- Destinos del servidor (no por MCP, Q128).

## Criterios de aceptación
```gherkin
Escenario: registrar por aprobación
  Dado un Token de IA de "ana" con alcance "Fotos"
  Cuando pide configure_replication register del volumen USB-ANA con la raíz "Fotos"
  Entonces recibe approval_required y "ana" ve la solicitud con el aviso de export sin cifrar

Escenario: aprobación con contraseña
  Cuando "ana" aprueba con su prueba de reautenticación
  Entonces se crea el Destino PendingMarker con "ana" como autora y approvalId en la auditoría

Escenario: permiso denegado, sin contraseña
  Cuando "ana" aprueba sin prueba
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
| Aplicación | Preparación, descripción, huella y ejecución |
| Contrato MCP | Solicitud y aprobación de extremo a extremo |

## Notas de diseño
- Sin cambios en Approvals ni en la lista cerrada de 0304.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
