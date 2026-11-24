---
id: 0381
titulo: Ejecutar el export en el agente de forma incremental, con papelera del disco, verificación y fallos
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0019, ADR-0031]
depende_de: [0380]
estado: pendiente
---

## Contexto
Motor del export del PC: [agente-pc.md §20.3](../../docs/modules/agente-pc.md#203-ciclo) y [replication.md §9.4](../../docs/modules/replication.md#94-ejecución-de-export-en-el-pc-adr-0041).

## Alcance
- Abrir la Ejecución, esperar el inventario (cada 10 s), recorrerlo por páginas y aplicar los pasos 5–8 de [replication.md §9.3](../../docs/modules/replication.md#93-ejecución-de-export-en-el-servidor), en este orden: copia incremental, renombrados, CAS o papelera para lo sustituido, papelera para lo que sobra con su motivo, metadatos sin ACL, confirmación (`CommitAsync`) y, **solo al final y después de confirmar**, la purga de la papelera vencida (una sola vez por Ejecución; no hay purga al principio), con descargas reanudables y el SHA-256 comprobado antes de renombrar.
- Verificación por muestreo o completa según el Destino; latido cada 60 s; incidencias por lotes; `complete`.
- Fallos: disco lleno (`disk_full`), disco extraído (`complete` con `state: interrupted` y `endReason: disk_disconnected`; si llega un `cancel` con el volumen desconectado, el servidor también la termina `Interrupted(disk_disconnected)`), `404` de contenido (`content_not_found` y papelera del disco con `out_of_scope`), `401` (para), `409 export_run_not_active` (para).
- Baja prioridad de CPU y E/S (la del proceso, §6 de agente-pc.md).

## Fuera de alcance
- Disparos y CLI (0382).

## Criterios de aceptación
```gherkin
Escenario: primer export
  Dado un Destino Active con 300 ficheros en el inventario
  Cuando el agente ejecuta el export
  Entonces escribe los 300 en el árbol legible, verifica 100 y la Ejecución queda Completed

Escenario: incremental
  Cuando se repite tras cambiar 2 ficheros en el servidor
  Entonces solo descarga 2

Escenario: permiso denegado, pérdida de lectura
  Dado un fichero ya en el disco cuya carpeta deja de ser legible para "ana"
  Cuando se exporta otra vez
  Entonces el fichero va a la papelera del disco con out_of_scope

Escenario: disco extraído a mitad
  Cuando se extrae el disco
  Entonces la Ejecución termina Interrupted(disk_disconnected), no Cancelled, y la siguiente Ejecución sigue por hash

Escenario: la purga va al final
  Dado un disco con papelera vencida y una Ejecución que falla a mitad de la copia
  Cuando termina la Ejecución
  Entonces la papelera vencida no se ha purgado (la purga solo corre tras confirmar la Ejecución)

Escenario: error, contenido alterado en tránsito
  Cuando el SHA-256 descargado no coincide
  Entonces se reintenta una vez y después se registra hash_mismatch sin dejar el fichero
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Motor con *fakes* del cliente y del disco (tabla de casos) |
| Integración | Motor contra el servidor en proceso y un directorio temporal |

## Notas de diseño
- Las condiciones de red y energía de los Jobs no se aplican al export (decisión del agente).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
