---
id: 0369
titulo: Verificar el export por muestreo o entero y publicar el informe de la Ejecución
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0017]
depende_de: [0366]
estado: pendiente
---

## Contexto
Decisión del usuario: releer y comprobar el hash del 1 % de lo escrito (mínimo 100 ficheros) en cada export; la verificación completa se lanza a mano o se configura por disco. Ver [replication.md §9.6](../../docs/modules/replication.md#96-verificación).

## Alcance
- Muestra al azar entre lo escrito en la Ejecución según `VerifySamplePercent` y `VerifyMinFiles` del Destino (todos si hay menos), más el volcado entero si se escribió; con `VerifyMode = Full`, todo el manifiesto.
- Ejecución `Verify` (`RequestVerifyRun`): recorre árbol, CAS y volcado.
- `verify_mismatch` → `corrupt = 1` en el manifiesto, `CompletedWithErrors`; la siguiente Ejecución reescribe lo corrupto.
- Informe: `Stats` con la verificación, `EndReason`, incidencias por páginas.
- El inventario (`ExportRunItem`) se **borra al terminar** la Ejecución, en la misma transacción que su estado final; nunca el de una Ejecución activa. `PurgeOrphanInventories` (diario) borra los que quedaran por una caída.

## Fuera de alcance
- Pantalla del informe (0390).

## Criterios de aceptación
```gherkin
Escenario: muestra mínima
  Dada una Ejecución que escribió 50 ficheros
  Cuando se verifica con 1 % y mínimo 100
  Entonces se comprueban los 50

Escenario: muestra del 1 %
  Dada una Ejecución que escribió 20 000 ficheros
  Entonces se comprueban 200

Escenario: corrupción detectada
  Dado un fichero alterado en el disco entre la escritura y la verificación
  Cuando se verifica
  Entonces la Ejecución acaba CompletedWithErrors con verify_mismatch y la siguiente lo reescribe

Escenario: inventario borrado al terminar
  Cuando una Ejecución acaba en cualquier estado final
  Entonces su inventario ya no está y el de otra Ejecución activa sigue intacto

Escenario: permiso denegado, verificación ajena
  Cuando "luis" pide la verificación completa de un Destino de otro usuario
  Entonces 404 target_not_found

Escenario: error, disco desconectado durante la verificación completa
  Entonces la Ejecución Verify acaba Interrupted(disk_disconnected) sin marcar nada como corrupto
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tamaño de la muestra (tabla), elección al azar con semilla |
| Integración | Corrupción inyectada en un directorio temporal; borrado del inventario al terminar y de los huérfanos |

## Notas de diseño
- En Windows la relectura puede venir de la caché (limitación documentada en §9.6).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
