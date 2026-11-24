---
id: 0204
titulo: Restaurar ficheros de forma segura en el equipo sin sobrescribir por defecto
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0031]
depende_de: [0189, 0191, 0192, 0193]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar no sobrescribe por defecto (carpeta nueva o salta lo que existe); `--overwrite` mueve el fichero reemplazado a la papelera del sistema si es posible; lo restaurado no cuenta como cambio si el hash coincide. Amenazas: path traversal, escritura fuera de la carpeta destino, enlaces y *junctions*. Ver [agente-pc.md §9](../../docs/modules/agente-pc.md#9-restauración).

## Alcance
- `RestoreEngine` en `Core`: plan desde el listado (0189) guardado en `RestoreItem`, también con los Nodos en la papelera si se pidió `includeTrash` (decisión del usuario U2, 2026-11-09); saneado de nombres por plataforma (`PathRules`) con colisiones ` (n)`; comprobación del prefijo tras `GetFullPath`.
- **Sin ventana de carrera** (revisión del PR #14, N9): la ruta destino se recorre con manejadores de carpeta abiertos sin seguir enlaces (`OpenDestinationRootAsync`, `OpenOrCreateChildDirectoryAsync`); rechazo de un destino que otros usuarios pueden escribir; temporal `.dc-restore-<aleatorio>.tmp` con `O_CREAT | O_EXCL | O_NOFOLLOW`.
- Descarga al temporal (4 a la vez), verificación del SHA-256 (un reintento), `mtime` = `SourceMTime` ([Q102](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), confirmada por el usuario el 2026-11-09 con la precisión N12), movimiento atómico dentro del manejador de carpeta.
- Lo que existe: se salta (o cuenta como restaurado si tiene el mismo hash); con `overwrite`, `ITrashBin` y, si no hay papelera, renombrado `.dc-replaced-<fecha>`.
- Índice (N12): si la ruta está en un origen, `Confirmed` con lo restaurado siempre que el hash coincida con el de la **Versión restaurada** (actual o anterior), para no crear una Versión duplicada.
- `--in-place` se serializa con las Ejecuciones del mismo Job (N10).
- Reanudación con el mismo plan; limpieza de temporales huérfanos.

## Fuera de alcance
- La orden y sus opciones (0205). Papelera real de Linux (0218; hasta entonces, el renombrado `.dc-replaced-<fecha>`). Sacar Nodos de la papelera en el servidor (PWA).

## Criterios de aceptación
```gherkin
Escenario: restaurar en una carpeta nueva
  Dado "Docs" con 3 ficheros en el DeviceRoot
  Cuando se restaura en una carpeta destino vacía
  Entonces aparecen los 3 con su contenido verificado y su mtime de origen

Escenario: no sobrescribe por defecto
  Dado un destino que ya tiene "a.txt" con otro contenido
  Cuando se restaura "Docs" sin overwrite
  Entonces "a.txt" no cambia y queda anotado como exists

Escenario: overwrite manda el reemplazado a la papelera
  Dado el mismo destino
  Cuando se restaura con overwrite
  Entonces el "a.txt" anterior está en la papelera del sistema (o renombrado .dc-replaced-<fecha> si no hay papelera) y el nuevo tiene el contenido de la Versión

Escenario: error, nombre hostil del servidor en Windows
  Dado un File del servidor llamado "..\..\evil.txt" (válido en E2 porque "\" no es separador allí)
  Cuando se restaura en Windows
  Entonces se escribe ".._.._evil.txt" dentro del destino y se anota el cambio de nombre

Escenario: error, junction en el destino
  Dado una junction "Docs" dentro de la carpeta destino que apunta a C:\Windows
  Cuando se restaura "Docs"
  Entonces ningún fichero se escribe bajo esa junction y los elementos se anotan reparse_point_in_path

Escenario: contenido alterado
  Dado un servidor de pruebas que devuelve bytes que no coinciden con el sha256 de la Versión
  Cuando se restaura ese fichero
  Entonces se reintenta una vez, después se anota hash_mismatch y no queda nada con el nombre final

Escenario: lo restaurado no se vuelve a subir
  Dado "a.txt" de un origen restaurado en su sitio con la Versión actual
  Cuando se ejecuta el siguiente backup
  Entonces "a.txt" no es candidato

Escenario: Versión anterior restaurada en su sitio (N12)
  Dado "a.txt" con Versiones V1 y V2 (actual) y V1 restaurada en su sitio con overwrite
  Cuando se ejecuta el siguiente backup
  Entonces "a.txt" no es candidato y en el servidor no aparece ninguna Versión nueva

Escenario: error, enlace cambiado durante la restauración (N9)
  Dado una restauración de "Docs" en curso con la carpeta destino/Docs ya abierta por el agente
  Cuando otro proceso sustituye destino/Docs por un enlace a otra carpeta
  Entonces los ficheros siguientes se escriben en la carpeta original o se rechazan, nunca en el destino del enlace

Escenario: permiso denegado, destino escribible por otros (N9)
  Dado una carpeta destino con escritura para todos los usuarios (sin sticky del propietario)
  Cuando se restaura en ella
  Entonces la restauración no empieza y explica por qué

Escenario: in-place espera a la Ejecución del Job (N10)
  Dado una Ejecución de "Docs" en curso
  Cuando se pide restore Docs --in-place
  Entonces la restauración espera a que termine la Ejecución y la pauta no abre otra de "Docs" hasta que acabe la restauración

Escenario: permiso denegado en la carpeta destino
  Dado una carpeta destino sin permiso de escritura para el usuario
  Cuando se restaura
  Entonces los elementos se anotan como fallidos con el motivo y no se escribe nada fuera del destino
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Saneado (propiedad: ningún resultado contiene separadores, ninguno es `.` o `..`, todos quedan dentro del destino; tabla de nombres reservados), decisiones de existe, sobrescribe y papelera |
| Integración | Linux real con enlaces simbólicos en el destino y un servidor falso de contenido; Windows en 0213 |

## Notas de diseño
- Ninguna operación de la restauración cambia nada en el servidor.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
