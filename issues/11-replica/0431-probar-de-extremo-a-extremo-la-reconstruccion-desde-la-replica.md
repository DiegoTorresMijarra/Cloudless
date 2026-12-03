---
id: 0431
titulo: Probar de extremo a extremo la reconstrucción desde la réplica y documentar el procedimiento
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0017]
depende_de: [0373, 0425, 0429, 0430]
estado: pendiente
---

## Contexto
ADR-0017 («Recuperación») exige probar la reconstrucción de extremo a extremo; E10 lo hace desde un disco (0373). Ver [replication-s3.md §16](../../docs/modules/replication-s3.md#16-restauración).

## Alcance
- E2E en `tests/E2E.Recovery`: servidor con datos, un Dispositivo vinculado, ACL y Jobs → Destino S3 en el motor local con un vínculo de servidor completo y volcado → réplica confirmada → servidor nuevo vacío → `restore-from-replica` (también cortado y reanudado) → mismos usuarios, árbol, Versiones, ACL y Jobs; contraseñas por `identity recover` e Invitaciones; Destinos `Disabled(server_restored)`; reconectar el Destino S3 con credenciales y kit; primera Ejecución manual; el servidor original, si sigue, queda relevado.
- Caso de réplica de alcance parcial sin volcado: servidor nuevo → conectar la réplica **en solo lectura** → restaurar una carpeta (API) mientras el servidor original sigue replicando sin errores (simulacro, U5).
- Caso «réplica activa»: `restore-from-replica --dry-run` con el original todavía escribiendo avisa de las confirmaciones posteriores al volcado.
- Guía `docs/setup/recuperacion-desde-replica.md` (qué hace falta: kit, credenciales, versión; pasos; reanudar; qué no se restaura; qué hacer después; coste de salida del proveedor; **cómo hacer un simulacro** en solo lectura o con `restore-from-replica` en un servidor de pruebas; y el aviso de que, si otro servidor sigue escribiendo en la réplica, tomarla lo deja sin replicar) y su fila en el índice de `docs/README.md`.

## Fuera de alcance
- Proveedores reales.

## Criterios de aceptación
```gherkin
Escenario: reconstrucción completa
  Dado el escenario descrito
  Cuando se reconstruye desde la réplica
  Entonces el servidor nuevo tiene los mismos datos que tenía el volcado y ningún secreto restaurado

Escenario: réplica parcial en solo lectura
  Dado una réplica de una carpeta sin volcado cuyo servidor original sigue replicando
  Cuando un servidor nuevo la conecta en solo lectura con el kit
  Entonces puede restaurar esa carpeta en un Espacio y el original no deja de replicar

Escenario: réplica activa en el simulacro
  Dado el servidor original escribiendo en la réplica
  Cuando se ejecuta restore-from-replica --dry-run en otro servidor
  Entonces el informe avisa de las confirmaciones posteriores al volcado

Escenario: sin kit
  Cuando se intenta reconstruir sin kit
  Entonces el comando termina con un error que explica que la réplica es irrecuperable sin él
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Recuperación completa y parcial con contenedores |

## Notas de diseño
- Mismo armazón que 0373.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
