---
id: 0142
titulo: Descargar carpetas como ZIP sin compresión en streaming con límites
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0005, ADR-0007, ADR-0019, ADR-0029]
depende_de: [0138, 0141]
estado: pendiente
---

## Contexto
Decisión del usuario: descarga de carpetas como ZIP **sin compresión** en **streaming** con los ficheros legibles; límite configurable (propuesta local: 20 GiB o 10 000 ficheros); para más, el export de [ADR-0019](../../docs/adr/0019-export-disco-externo.md). Un ZIP enorme es una vía de denegación de servicio y de fuga (nombres de lo que no se puede leer, rutas que escapan al extraer). Ver [storage.md §12.5](../../docs/modules/storage.md#125-descarga-de-carpetas-en-zip).

## Alcance
- `POST /api/nodes/{id}/zip-tickets` (Sesión `Pwa`, `read` con la regla del `404`): recorrido por niveles en una transacción de solo lectura `REPEATABLE READ`, solo por carpetas legibles y con los `File` activos legibles (atajo por base de 0139); corte al superar `Storage:Zip:MaxFiles` o `Storage:Zip:MaxBytes` (ajustes de negocio de 0138) con `413 zip_too_large`; ticket ZIP de un solo uso con la lista preparada, que caduca si no empieza en 60 s (`ContentTicket:AttachmentStartTimeout`, decisión del usuario D3).
- Límite de examen `Zip:MaxScan` (50 000 Nodos examinados, legibles o no) → `413 zip_scan_limit_exceeded` con `{scanned, maxScan}` (revisión del PR #12, N3).
- Revalidación durante la descarga cada `Zip:RecheckEveryFiles` (100) ficheros o `Zip:RecheckEveryBytes` (256 MiB): `IsSessionActiveAsync` y `read` sobre la raíz con el principal guardado; si falla, se corta la descarga y se audita `storage.access.denied` (N2).
- `GET /api/content/{ticket}` de un ticket ZIP: `ZipArchive` sobre el cuerpo, `NoCompression`, UTF-8, Zip64 cuando haga falta, carpetas vacías legibles como entradas de directorio, fecha = `SourceMTime` acotada al formato; sin `Range`.
- Saneado de nombres de las entradas (storage.md §12.5) con sufijo ` (n)` para las colisiones.
- Límites `Zip:MaxConcurrentPerUser` y `Zip:MaxConcurrentGlobal` → `429 too_many_zip_downloads` con `Retry-After`.
- Corte de la descarga si falta un Blob (`blob_missing`, registrado como en storage.md §6.9) o si el cliente se desconecta.
- Auditoría `storage.zip.prepared` con `NodeId`, `fileCount` y `totalBytes`.

## Fuera de alcance
- Export a disco externo (E10). Botón en la PWA (0157). Medición con árboles grandes (0176).

## Criterios de aceptación
```gherkin
Escenario: descargar una carpeta legible
  Dado la carpeta "Viajes" con 3 ficheros y una subcarpeta vacía "Pendiente"
  Cuando "lucia" pide un ticket ZIP y lo descarga
  Entonces recibe application/zip con attachment "Viajes.zip"; abierto con ZipArchive y con unzip contiene los 3 ficheros con su contenido y la carpeta vacía, sin compresión

Escenario: lo que no se puede leer no aparece
  Dado "pablo" con read en "Viajes" y Deny = read en "Viajes/Privado" y en "Viajes/nota.txt"
  Cuando "pablo" descarga el ZIP de "Viajes"
  Entonces no hay ninguna entrada cuyo nombre contenga "Privado" ni "nota.txt"

Escenario: nombres que escaparían al extraer
  Dado un fichero llamado "..\..\evil.bat" y otro "CON"
  Cuando se descarga el ZIP de su carpeta
  Entonces las entradas son ".._.._evil.bat" (sin "\") y "_CON", ninguna entrada contiene un segmento ".." y extraer el ZIP no escribe fuera de la carpeta destino

Escenario: error, carpeta demasiado grande
  Dado Storage:Zip:MaxFiles = 100 y una carpeta con 150 ficheros legibles
  Cuando "lucia" pide un ticket ZIP
  Entonces responde 413 zip_too_large con fileCount ≥ 101, maxFiles 100 y la sugerencia del export, y no se emite ticket

Escenario: error, demasiadas descargas a la vez
  Dado Zip:MaxConcurrentPerUser = 2 y dos descargas en curso de "lucia"
  Cuando pide una tercera
  Entonces responde 429 too_many_zip_downloads con Retry-After

Escenario: error, demasiados Nodos que examinar
  Dado Zip:MaxScan = 1000 y una carpeta con 5000 subcarpetas que "pablo" no puede leer y un fichero legible
  Cuando "pablo" pide un ticket ZIP
  Entonces responde 413 zip_scan_limit_exceeded con scanned ≥ 1000 sin recorrer el resto

Escenario: permiso denegado durante la descarga
  Dado Zip:RecheckEveryFiles = 10 y una descarga en curso de "pablo" de una carpeta de 50 ficheros compartida con él
  Cuando "lucia" le quita la ACE tras el fichero 5
  Entonces la descarga se corta antes del fichero 21, el ZIP recibido está incompleto y se audita storage.access.denied

Escenario: el ticket ZIP es de un solo uso
  Dado un ticket ZIP ya usado
  Cuando se vuelve a pedir
  Entonces responde 404 content_ticket_invalid

Escenario: permiso denegado sin read sobre la carpeta
  Dado "pablo" sin read sobre "Lucía/Privado"
  Cuando pide un ticket ZIP de "Lucía/Privado"
  Entonces responde 404 node_not_found y se audita storage.access.denied

Escenario: auditoría de la descarga
  Dado un ticket ZIP emitido para "Viajes"
  Cuando se consulta la auditoría
  Entonces hay una entrada storage.zip.prepared con fileCount y totalBytes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Saneado de nombres (propiedad: ningún segmento contiene `\` ni `/`, ninguno es `..`, no hay dos entradas iguales; tabla con nombres reservados de Windows, puntos y espacios finales) |
| Integración | Los escenarios con PostgreSQL y FileSystem; un ZIP con un fichero mayor de 4 GiB (Zip64) solo con `DC_RUN_PERFORMANCE=1`; desconexión del cliente a mitad |

## Notas de diseño
- Sin dependencias nuevas: `System.IO.Compression` admite escribir sobre un flujo no posicionable con descriptores de datos.
- La gracia del GC (7 días) garantiza que lo listado sigue legible durante la descarga (storage.md §12.5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
