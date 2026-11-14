---
id: 0316
titulo: Registrar avisos con plantillas saneadas, enlaces de lista cerrada, deduplicación y agregación
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0020, ADR-0002]
depende_de: [0020, 0048, 0313]
estado: pendiente
---

## Contexto
Decisión del usuario: contenido mínimo y con enlace, sin nombres de ficheros ni rutas; cada usuario solo recibe lo suyo. `RecordNotice` es el caso de uso común que llaman los manejadores de eventos (0317–0324). Ver [notifications.md §7](../../docs/modules/notifications.md#7-registro-de-avisos).

## Alcance
- `RecordNotice(type, recipients, data, sourceKey)`: inserta primero `NoticeSource(SourceKey)` y, si ya existía, no toca nada (tampoco un aviso agregado, N5); comprueba que el destinatario está activo (`IIdentityQueries`) y que el tipo está activado (§2.3); rellena la plantilla de §7.2; aplica `GroupKey` y `RenotifyAfter` (§7.4); crea aviso y entregas `Pending` (o `Available` en Android) en **una** transacción para cada canal `Active` del usuario con el tipo activado; despierta al despachador.
- Plantillas en español en recursos del servidor con variables por nombre; `DisplayText.Sanitize` y recorte a 40 grafemas; título ≤ 80 y resumen ≤ 200.
- Catálogo cerrado de etiquetas de operaciones aprobables, de `EndReason` y de trabajos de mantenimiento.
- **Cambio de la revisión del PR #20 (N12)**: el tope por usuario y el *digest* salen a [0347](0347-limitar-los-avisos-por-usuario-y-enviar-el-resumen.md).
- Destinatarios: el admin gestor no recibe avisos de sus asignados ([Q123](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Fuera de alcance
- Cada origen de eventos (0317–0324). Envío (0326 y siguientes).

## Criterios de aceptación
```gherkin
Escenario: aviso con entregas
  Dado "ana" con un webhook y una suscripción Web Push activos con backup.run_failed
  Cuando se registra backup.run_failed para "ana"
  Entonces hay un aviso en su centro de avisos y dos entregas Pending

Escenario: idempotencia
  Cuando se registra dos veces con el mismo sourceKey
  Entonces hay un solo aviso y las mismas entregas

Escenario: agregación
  Dado un aviso backup.run_failed del Job J sin leer, notificado hace 2 h
  Cuando falla otra Ejecución de J
  Entonces el aviso pasa a Count 2, su resumen cambia y no se crean entregas (RenotifyAfter 24 h)

Escenario: inyección en un nombre
  Dado un Dispositivo llamado "<script>x</script>‮evil\nlínea"
  Cuando se registra un aviso con su nombre
  Entonces el resumen lleva el nombre sin controles ni bidi, en una línea, recortado y entre comillas angulares, y nunca un nombre de fichero ni de Job

Escenario: permiso denegado, nadie recibe avisos de otro
  Dado un evento de un Dispositivo de "ana"
  Cuando se registra el aviso
  Entonces ningún otro usuario (ni su admin gestor ni el superadmin) recibe un aviso personal

Escenario: tipo desactivado
  Dado "ana" con backup.run_completed desactivado (por defecto)
  Cuando se registra
  Entonces no se crea nada

Escenario: evento repetido dentro de un grupo agregado (N5)
  Dado un aviso backup.run_failed del Job J con Count 2, formado por las Ejecuciones R1 y R2
  Cuando llega otra vez el evento de R2 (o la reconciliación lo vuelve a registrar)
  Entonces Count sigue en 2, el resumen no cambia y no se crean entregas

Escenario: error, destinatario desactivado
  Dado "ana" desactivada
  Cuando se registra un aviso para ella
  Entonces no se crea nada y no falla el manejador
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada fila de §7.2 con fakes; saneado (tabla con controles, bidi, anchura cero, longitud); agregación e idempotencia con avisos agregados |
| Integración | Transacción única de aviso y entregas con PostgreSQL |

## Notas de diseño
- El manejador nunca hace HTTP; si falla, se registra y el caso de uso de origen no se entera (Q36). Sin reconciliación (§7.1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
