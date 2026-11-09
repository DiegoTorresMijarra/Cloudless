---
id: 0194
titulo: Implementar el sistema de ficheros de Windows con rutas largas, reparse points y ficheros bloqueados
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0013, ADR-0017]
depende_de: [0191]
estado: pendiente
---

## Contexto
Decisiones del usuario para E6: normalización de rutas de Windows (mayúsculas, separadores, rutas largas `\\?\`) frente a las reglas de E4; enlaces simbólicos y *junctions* no se siguen; ficheros bloqueados omitidos con una incidencia y reintentados; unidades de red fuera del MVP. Ver [agente-pc.md §2.4, §4.5 y §4.6](../../docs/modules/agente-pc.md#45-rutas-y-nombres-frente-a-las-reglas-de-e4).

## Alcance
- `IFileSystem` de Windows: rutas extendidas cuando hace falta, raíz normalizada (letra en mayúsculas, sin separador final), ruta relativa con `/`; atributos `ReparsePoint` (enlaces, *junctions*, puntos de montaje) no seguidos; `RecallOnDataAccess`, `RecallOnOpen` y `Offline` marcados como marcadores de la nube sin abrirlos; identidad de la raíz = **GUID del volumen** y su número de serie junto al `FileId` (revisión del PR #14, B1); `FileIdentityStable = false` en FAT/exFAT; sonda de la raíz (inexistente, `DriveType.Network` y UNC → `Unsupported`, unidad extraíble sin medio → `NotFound`); violación de uso compartido → `FileLockedException`.
- Restauración con manejadores de carpeta abiertos con `FILE_FLAG_OPEN_REPARSE_POINT` y `FILE_FLAG_BACKUP_SEMANTICS`, comprobados (no son *reparse points*) y **mantenidos abiertos** mientras se escribe debajo; temporal con `CREATE_NEW` relativo al manejador (`NtCreateFile` con `RootDirectory`) y renombrado con `SetFileInformationByHandle(FileRenameInfo)`; rechazo de una carpeta destino con escritura para `Everyone`, `Users` o `Authenticated Users` (N9).
- `PathRules` de Windows (nombres reservados, caracteres no válidos, sin distinguir mayúsculas) para la restauración.
- `IChangeWatcher` con `FileSystemWatcher` y búfer de 64 KiB.

## Fuera de alcance
- Secretos, energía, red, proceso y papelera (0195). Pruebas en el runner de Windows de extremo a extremo (0213).

## Criterios de aceptación
```gherkin
Escenario: ruta de más de 260 caracteres
  Dado un origen con un fichero a 300 caracteres de profundidad
  Cuando se enumera y se lee
  Entonces aparece con su ruta relativa con "/" y se lee entero

Escenario: junction no se sigue
  Dado una junction dentro del origen que apunta a C:\Windows
  Cuando se enumera el origen
  Entonces la junction aparece como enlace y no se lista nada de su destino

Escenario: marcador de OneDrive
  Dado un fichero con el atributo RecallOnDataAccess
  Cuando se enumera
  Entonces se marca como marcador de la nube y no se abre

Escenario: error, fichero bloqueado
  Dado un fichero abierto por otro proceso con FileShare.None
  Cuando se llama a OpenReadAsync
  Entonces lanza FileLockedException

Escenario: otro disco en la misma letra (B1)
  Dado un origen "E:\Fotos" con línea base en un disco y otro disco con la misma estructura conectado después como E:
  Cuando se sondea la raíz
  Entonces las identidades difieren (GUID del volumen distinto)

Escenario: unidad de red
  Dado una letra de unidad de red o, por defensa, un origen "\\servidor\recurso\docs" guardado antes de que el servidor rechazara las rutas UNC (Q100)
  Cuando se sondea
  Entonces el resultado es Unsupported

Escenario: permiso denegado
  Dado una carpeta del origen con una ACL que deniega la lectura al usuario
  Cuando se enumera
  Entonces esa carpeta se informa como ilegible y el resto se enumera
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 de `IFileSystem` e `IChangeWatcher` en el runner de Windows (categoría `Windows`) |
| Unidad | Normalización de la raíz y de rutas relativas (tabla con mayúsculas, `\\?\`, `\\?\UNC\`, separador final) en cualquier plataforma |

## Notas de diseño
- Los marcadores de la nube se simulan en las pruebas fijando el atributo sobre un fichero normal.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
