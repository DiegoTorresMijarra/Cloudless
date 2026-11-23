---
id: 0436
titulo: Configurar vínculos de réplica por aprobación con configure_replication
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0037, ADR-0044]
depende_de: [0385, 0414, 0435]
estado: pendiente
---

## Contexto
Decisión del usuario: configurar solo por `configure_replication` con aprobación (ADR-0024/0036) y reautenticación si añade el volcado. Ver [approvals.md §16](../../docs/modules/approvals.md#16-ampliaciones-de-e11) y [mcp.md §15.3](../../docs/modules/mcp.md#153-configure_replication-para-vínculos).

## Alcance
- Operaciones `add_binding`, `update_binding` y `remove_binding` de `replication.configure` sobre Destinos S3 no `Retired` si el dueño de la credencial es superadmin.
- `PrepareAsync`: raíces nuevas y actuales en el alcance y legibles sin bases; servidor completo → `invalid_binding` (`full_server_not_allowed_for_ai`); huella de objetivos con el Destino, el vínculo y las raíces.
- `ExecuteAsync`: `AddBinding`/`UpdateBinding`/`RemoveBinding` con el dueño en su Sesión `Pwa`; `export_dump` en `extraReauthProofs` si añadiera el volcado.
- `DescribeAsync` con el resumen de §15.3 y el aviso «Se subirá cifrada al proveedor».
- Crear Destinos, cambiar conexión o credenciales, el kit, reconectar, borrar lo remoto y restaurar no son operaciones aprobables.

## Fuera de alcance
- La bandeja (existe desde E8).

## Criterios de aceptación
```gherkin
Escenario: añadir un vínculo
  Dado un Token de IA del superadmin con alcance sobre /Familia
  Cuando pide configure_replication add_binding de /Familia/Documentos
  Entonces se crea una solicitud de aprobación y, al aprobarla con contraseña, el vínculo existe

Escenario: servidor completo
  Cuando pide add_binding sin raíz (servidor completo)
  Entonces invalid_binding (full_server_not_allowed_for_ai) y no se crea solicitud

Escenario: permiso denegado, raíz fuera de alcance
  Cuando pide un vínculo de /Trabajo, fuera de su alcance
  Entonces node_not_found

Escenario: aprobar sin contraseña
  Cuando el superadmin aprueba sin prueba de reautenticación
  Entonces la aprobación se rechaza y la solicitud sigue Pending

Escenario: cambio entre pedir y aprobar
  Dado que el vínculo cambió de versión tras pedir la solicitud
  Cuando se aprueba
  Entonces falla por huella de objetivos

Escenario: parte de E10 con un Destino S3
  Cuando la IA pide configure_replication update (operación de E10) con el targetId de un Destino S3
  Entonces target_not_found y no se crea solicitud

Escenario: vínculo en un Destino en solo lectura
  Cuando la IA pide add_binding sobre un Destino S3 ReadOnly
  Entonces target_not_found (no es visible para una IA)

Escenario: crear un Destino por MCP
  Cuando la IA intenta una operación register sobre un Destino S3
  Entonces se rechaza con invalid_arguments y no se crea solicitud
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `PrepareAsync`, `ExecuteAsync`, huella |
| Integración | Flujo completo de aprobación con reautenticación |

## Notas de diseño
- `invalid_arguments` es el código de E8 para argumentos fuera del esquema ([mcp.md](../../docs/modules/mcp.md)): con `targetId` de un Destino S3, `operation` solo admite las tres de vínculos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
