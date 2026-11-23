---
id: 0428
titulo: Probar de extremo a extremo la reconstrucción desde la réplica y documentar el procedimiento
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0017]
depende_de: [0373, 0426, 0427]
estado: pendiente
---

## Contexto
ADR-0017 («Recuperación») exige probar la reconstrucción de extremo a extremo; E10 lo hace desde un disco (0373). Ver [replication.md §18.16](../../docs/modules/replication.md#1816-restauración).

## Alcance
- E2E en `tests/E2E.Recovery`: servidor con datos, un Dispositivo vinculado, ACL y Jobs → Destino S3 en el motor local con un vínculo de servidor completo y volcado → réplica confirmada → servidor nuevo vacío → `restore-from-replica` (también cortado y reanudado) → mismos usuarios, árbol, Versiones, ACL y Jobs; contraseñas por `identity recover` e Invitaciones; Destinos `Disabled(server_restored)`; reconectar el Destino S3 con credenciales y kit; primera Ejecución manual; el servidor original, si sigue, queda relevado.
- Caso de réplica de alcance parcial sin volcado: servidor nuevo → conectar la réplica → restaurar una carpeta desde la PWA (API).
- Guía `docs/setup/recuperacion-desde-replica.md` (qué hace falta: kit, credenciales, versión; pasos; reanudar; qué no se restaura; qué hacer después; coste de salida del proveedor) y su fila en el índice de `docs/README.md`.

## Fuera de alcance
- Proveedores reales.

## Criterios de aceptación
```gherkin
Escenario: reconstrucción completa
  Dado el escenario descrito
  Cuando se reconstruye desde la réplica
  Entonces el servidor nuevo tiene los mismos datos que tenía el volcado y ningún secreto restaurado

Escenario: réplica parcial
  Dado una réplica de una carpeta sin volcado
  Cuando un servidor nuevo la conecta con el kit
  Entonces puede restaurar esa carpeta en un Espacio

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
