---
id: 0171
titulo: Confirmar o rechazar borrados masivos desde la PWA
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0013, ADR-0027]
depende_de: [0121, 0170]
estado: pendiente
---

## Contexto
E4 retiene los borrados masivos (más de 100 ficheros, o más del 20 % de un origen con al menos 50, Q75) hasta que el propietario del Dispositivo los confirma (0121). Solo el propietario ve la lista de rutas (Q83). La pantalla es de E5. Ver [pwa.md §9](../../docs/modules/pwa.md#9-backup-jobs-ejecuciones-y-borrados-masivos).

## Alcance
- Aviso en el detalle del Job y en la lista de Jobs cuando hay un borrado pendiente (`GET /api/backup/jobs/{id}/pending-deletions`), con número de ficheros y caducidad.
- Detalle con la lista paginada de rutas (`GET /api/backup/pending-deletions/{id}?offset=&limit=`).
- «Enviar a la papelera»: casilla «Entiendo que se enviarán N ficheros a la papelera» y confirmación (`POST …/confirm` con `confirm: true`); resultado con los enviados y los saltados (`seen_by_later_run`).
- «Rechazar» (`POST …/reject`), que no toca nada.
- Mensajes de `pending_deletion_not_pending` y `confirmation_required`.

## Fuera de alcance
- Aviso por Web Push (E9).

## Criterios de aceptación
```gherkin
Escenario: confirmar un borrado masivo
  Dado un borrado pendiente de 150 ficheros del Job "Cámara" de "lucia"
  Cuando "lucia" abre el aviso, revisa la lista, marca la casilla y confirma
  Entonces ve "150 enviados a la papelera" (o los saltados con su motivo) y el aviso desaparece

Escenario: rechazar
  Dado el mismo borrado pendiente
  Cuando "lucia" lo rechaza
  Entonces el aviso desaparece y los ficheros siguen activos

Escenario: error, otro borrado lo sustituyó
  Dado el detalle abierto y una Ejecución posterior que lo sustituye
  Cuando "lucia" confirma
  Entonces ve el mensaje de pending_deletion_not_pending y se recarga el aviso nuevo

Escenario: permiso denegado al superadmin y al admin gestor
  Dado el superadmin y "marta" (admin gestor de "lucia")
  Cuando abren el Job "Cámara"
  Entonces no ven el aviso ni la lista de rutas, solo el contador deletionPending del informe; la API responde 404 si la llaman

Escenario: accesibilidad
  Dado el detalle del borrado pendiente
  Cuando se recorre con el teclado
  Entonces la casilla y los botones tienen etiqueta y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Botón de confirmar desactivado sin la casilla; paginación |
| E2E (Playwright) | Los escenarios con un borrado masivo creado por un agente simulado por HTTP |

## Notas de diseño
- La casilla con el número es una decisión local para que el borrado no se confirme por un toque accidental en el móvil.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
