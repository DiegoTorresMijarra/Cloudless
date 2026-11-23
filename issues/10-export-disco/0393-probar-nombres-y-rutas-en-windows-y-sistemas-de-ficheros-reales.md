---
id: 0393
titulo: Probar nombres y rutas del export en Windows y en sistemas de ficheros reales
epica: E10 Export a disco externo
tipo: test
tamaño: M
adrs: [ADR-0019, ADR-0041]
depende_de: [0213, 0380]
estado: pendiente
---

## Contexto
Nombres y longitudes de ruta en Windows (MAX_PATH, reservados), mayúsculas y Unicode NFC/NFD. Ver [replication.md §5.4](../../docs/modules/replication.md#54-nombres-y-rutas-en-el-disco).

## Alcance
- Runner `windows-latest`: export del agente con un servidor falso a NTFS y, si el runner lo permite, a un VHD formateado en exFAT; nombres con `<>:"|?*\`, reservados, punto y espacio finales, rutas de 300 caracteres, colisiones por mayúsculas tras codificar; el árbol se abre con el Explorador de .NET (`Directory.EnumerateFiles`) y cada nombre se decodifica al original con el manifiesto.
- Linux: `vfat` y `exfat` en imágenes de bucle (si hay privilegios), nombres NFD creados a mano, `ext4` con el perfil Posix.

## Fuera de alcance
- Disco USB real (0397).

## Criterios de aceptación
```gherkin
Escenario: reservados en NTFS
  Dado un fichero del servidor llamado "AUX"
  Cuando se exporta a NTFS
  Entonces existe "_AUX" y el manifiesto lo devuelve a "AUX"

Escenario: ruta larga
  Dada una ruta relativa de 300 caracteres
  Cuando se exporta en Windows
  Entonces el fichero existe y el informe lleva path_long_for_windows

Escenario: permiso denegado, nombre que escapa
  Dado un nombre con "\..\" en el servidor
  Cuando se exporta
  Entonces se codifica y el fichero queda dentro de su carpeta

Escenario: error, exFAT no disponible
  Dado un runner sin exFAT
  Cuando corre la prueba de exFAT
  Entonces se omite con Skip explícito
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Windows | Los escenarios en el runner de Windows |
| Integración | Imágenes de bucle en Linux con privilegios |

## Notas de diseño
- Complementa la tabla de verdad de 0353 con sistemas de ficheros reales.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
