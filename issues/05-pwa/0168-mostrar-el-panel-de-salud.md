---
id: 0168
titulo: Mostrar el panel de salud del superadmin
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0025, ADR-0027]
depende_de: [0150, 0153]
estado: pendiente
---

## Contexto
Decisión del usuario: panel de salud solo para el superadmin, sin réplica: disco del almacén de Blobs y del staging, trabajos de mantenimiento, últimos backups y Jobs atrasados por Dispositivo. Los datos los da 0150. Ver [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta).

## Alcance
- `/admin/health` con tarjetas: almacén de Blobs (uso, libre, aviso; «no disponible» con S3, [Q92](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), staging (libre, comprometido, aviso), trabajos de mantenimiento de Storage, Ingest y Backup (última ejecución, estado y si corre ahora) y Dispositivos (última conexión, últimas Ejecuciones y Jobs atrasados, primero los más atrasados) con enlace a sus Jobs.
- Recarga manual y cada 60 s mientras la página está visible **(propuesta local)**.

## Fuera de alcance
- Errores de réplica y export (E10, E11). Lanzar trabajos de mantenimiento a mano (existe la API de E2; no se añade botón en E5).

## Criterios de aceptación
```gherkin
Escenario: Dispositivo con un Job atrasado
  Dado el "Portátil" de "lucia" con un Job atrasado desde ayer
  Cuando el superadmin abre /admin/health
  Entonces "Portátil" aparece el primero con la marca de atrasado y un enlace a sus Jobs

Escenario: aviso de disco
  Dado un almacén FileSystem con el 5 % libre (simulado en el servidor de pruebas)
  Cuando el superadmin abre el panel
  Entonces la tarjeta del almacén está resaltada con "Queda poco espacio"

Escenario: error, una de las tres consultas falla
  Dado /api/admin/health/ingest respondiendo 503
  Cuando el superadmin abre el panel
  Entonces las demás tarjetas se muestran y la del staging dice "No se pudo cargar" con "Reintentar"

Escenario: permiso denegado a un admin
  Dado "marta" (admin)
  Cuando navega a /admin/health
  Entonces vuelve a /files con el aviso de permiso denegado y la API responde 403 superadmin_required

Escenario: accesibilidad
  Dado el panel en el móvil
  Cuando se recorre con el teclado y con axe
  Entonces no hay infracciones serious ni critical y los avisos no dependen solo del color
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Composición de las tres respuestas y orden de los Dispositivos |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- La PWA compone tres respuestas independientes; una que falle no tumba el panel (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
