---
id: 0368
titulo: Parar limpio ante un disco lleno o desconectado y reanudar de forma idempotente
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0040]
depende_de: [0366]
estado: pendiente
---

## Contexto
Casos límite de [replication.md §9.7](../../docs/modules/replication.md#97-fallos-y-reanudación): disco lleno, disco desconectado a mitad, caída del servidor, corte entre renombrar y registrar.

## Alcance
- Estimación previa (lo nuevo contra el libre menos `MinFreeBytesMargin`, 1 GiB) con aviso en el informe; parada al bajar del margen o con `ENOSPC`: temporal borrado, lo registrado confirmado en el manifiesto, `Failed(disk_full)`.
- Error de E/S del disco → `Interrupted(disk_disconnected)`; el Destino pasa a desconectado.
- Trabajo `AbandonExportRuns` (cada 5 min): Ejecuciones del servidor sin latido de su trabajador → `Interrupted(server_restarted)`; del PC sin progreso en `DeviceRunInactivity` (30 min) → `Interrupted(inactivity)`.
- La siguiente Ejecución sigue por hash (lo escrito no se repite) y rehashea lo no registrado.

## Fuera de alcance
- El aviso (0387).

## Criterios de aceptación
```gherkin
Escenario: disco lleno
  Dado un disco con 2 GiB libres y 5 GiB por copiar
  Cuando corre el export
  Entonces copia por orden hasta dejar 1 GiB libre, acaba Failed(disk_full) y el manifiesto refleja lo copiado

Escenario: desconexión a mitad y reanudación
  Dado un export desconectado tras copiar 600 de 1000 ficheros
  Cuando se vuelve a conectar y se exporta
  Entonces solo se escriben los 400 restantes

Escenario: caída del servidor
  Dada una Ejecución Running cuando el proceso muere
  Cuando arranca de nuevo y corre AbandonExportRuns
  Entonces la Ejecución queda Interrupted(server_restarted) y el bloqueo del disco caduca a los 10 minutos

Escenario: permiso denegado, volcado tras disco lleno
  Dado un perfil con volcado
  Cuando la Ejecución acaba Failed(disk_full)
  Entonces el volcado nuevo no se coloca y el anterior sigue

Escenario: error, ENOSPC al escribir
  Cuando la escritura de un fichero recibe ENOSPC
  Entonces se borra su temporal y no queda ningún fichero a medias en el árbol
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | `tmpfs` pequeño (disco lleno), desmontaje a mitad (con privilegios; si no, `Skip` explícito), muerte del proceso |

## Notas de diseño
- El margen y los plazos son **propuestas locales**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
