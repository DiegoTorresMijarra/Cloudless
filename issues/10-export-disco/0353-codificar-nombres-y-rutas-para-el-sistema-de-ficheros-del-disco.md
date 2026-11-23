---
id: 0353
titulo: Codificar nombres y rutas para el sistema de ficheros del disco y registrarlos en el manifiesto
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019]
depende_de: [0352]
estado: pendiente
---

## Contexto
ADR-0019: los nombres no válidos en el sistema de ficheros destino se codifican y se registran. Reglas en [replication.md §5.4](../../docs/modules/replication.md#54-nombres-y-rutas-en-el-disco).

## Alcance
- Perfiles `WindowsCompatible` y `Posix`, elegidos por tipo de sistema de ficheros.
- Codificación reversible (`%XX`, reservados con `_`, punto o espacio finales), NFC, sufijo estable ` (~n)` ante colisiones (también por plegado de mayúsculas), recorte de segmentos > 255 con `~<8 hex>` conservando la extensión, aviso `path_long_for_windows` (> 240) y paso al CAS con `path_too_long`.
- Tabla `name_encodings` y asignación estable entre Ejecuciones.
- Tamaño máximo de fichero del sistema de ficheros (FAT32: 4 GiB − 1): `file_too_large_for_fs`, el fichero se omite y no se reintenta mientras no cambie su hash o el disco.
- Raíces de un Destino del PC bajo `Compartido/` cuando sus antepasados no son legibles (las rutas ya recortadas llegan del servidor).

## Fuera de alcance
- Escribir en el disco (0354).

## Criterios de aceptación
```gherkin
Escenario: carácter no válido en Windows
  Dado el perfil WindowsCompatible y el nombre "informe: final?.pdf"
  Cuando se codifica
  Entonces el nombre en el disco es "informe%3A final%3F.pdf" y queda registrado

Escenario: nombre reservado
  Dado el nombre "CON.txt" en el perfil WindowsCompatible
  Entonces se escribe "_CON.txt"

Escenario: colisión tras codificar
  Dados dos hermanos "a:b" y "a%3Ab"
  Cuando se codifican
  Entonces el segundo por NodeId recibe " (~1)" y la asignación se mantiene en la Ejecución siguiente

Escenario: NFD en el disco
  Dado un fichero del disco llamado "café" en NFD y el mismo nombre en NFC en el manifiesto
  Cuando se compara
  Entonces se trata como el mismo fichero

Escenario: error, ruta que no cabe
  Dada una ruta de 5000 bytes en el perfil Posix
  Cuando se calcula su sitio
  Entonces va al CAS con la incidencia path_too_long

Escenario: fichero demasiado grande para FAT32
  Dado un disco vfat y un fichero de 5 GiB
  Cuando se planifica dos Ejecuciones seguidas
  Entonces las dos lo omiten con file_too_large_for_fs sin intentar escribirlo

Escenario: perfil POSIX
  Dado el perfil Posix y el nombre "a:b"
  Entonces no se codifica
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Tabla de verdad de §5.4 y propiedades (FsCheck): decodificar(codificar(x)) = x, segmentos ≤ 255, sin colisiones entre hermanos, idempotencia de la asignación |

## Notas de diseño
- Mismas reglas de Windows que el ZIP de E5, pero reversibles: el ZIP sustituye por `_`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
