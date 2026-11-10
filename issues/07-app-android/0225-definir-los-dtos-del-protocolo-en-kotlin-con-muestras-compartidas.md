---
id: 0225
titulo: Definir los DTOs del protocolo en Kotlin y comprobarlos con muestras JSON generadas desde DeviceCloud.Contracts
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0017, ADR-0033]
depende_de: [0108, 0179, 0181, 0221, 0224]
estado: pendiente
---

## Contexto
El contrato del protocolo vive en C# (`Shared/DeviceCloud.Contracts`, 0108). La app no puede referenciarlo, así que sus DTOs Kotlin tienen que leer y escribir exactamente el mismo JSON. Ver [protocolo-backup.md §7](../../docs/modules/protocolo-backup.md#7-dtos-en-shareddevicecloudcontracts) y [app-android.md §16](../../docs/modules/app-android.md#16-estrategia-de-tests-adr-0017).

## Alcance
- Prueba .NET en `tests/Unit` que serializa un conjunto canónico de cada DTO del protocolo v1 (E4, ampliaciones de E6 y E7: Jobs con `device`, catálogo con APK, `client_source_access_lost`) y de los Problem Details del protocolo a `tests/Fixtures/protocol-v1/*.json`; falla si los ficheros del repositorio no coinciden (hay que regenerarlos a propósito).
- DTOs Kotlin en `:engine` (`app.devicecloud.engine.protocol.v1`) con `org.json` (sin bibliotecas de serialización, Q105): *camelCase*, enumeraciones en *snake_case*, campos desconocidos ignorados, `ContentHash` (`sha256:<hex>`), fechas RFC 3339 con milisegundos y `Z`.
- Constantes: cabeceras, códigos de error, metadatos tus, `ClientIssueCodes`.
- Prueba Kotlin que lee cada muestra, la vuelve a escribir y compara el JSON semánticamente.

## Fuera de alcance
- El canal HTTP y los clientes (0226, 0230, 0231).

## Criterios de aceptación
```gherkin
Escenario: paridad con las muestras
  Dado las muestras de tests/Fixtures/protocol-v1 generadas desde DeviceCloud.Contracts
  Cuando se ejecuta la prueba Kotlin de paridad
  Entonces cada muestra se lee y se vuelve a escribir con el mismo contenido

Escenario: error, cambio en C# sin regenerar
  Dado un campo nuevo en ManifestFileEntry
  Cuando se ejecuta la prueba .NET de las muestras
  Entonces falla e indica que hay que regenerar los ficheros

Escenario: error, el DTO Kotlin no admite un campo obligatorio nuevo
  Dado una muestra regenerada con un campo obligatorio que el DTO Kotlin no conoce
  Cuando se ejecuta la prueba de paridad
  Entonces falla e indica el DTO

Escenario: campo opcional desconocido
  Dado una respuesta de Jobs con un campo nuevo que el DTO no conoce
  Cuando el motor la lee
  Entonces lo ignora sin error (aditivo, protocolo §2)

Escenario: hash mal formado
  Dado "sha256:ABC" en una respuesta
  Cuando se lee como ContentHash
  Entonces se rechaza con un error de protocolo

Escenario: permiso denegado en Problem Details
  Dado la muestra de 403 session_kind_not_allowed
  Cuando se lee
  Entonces el código y el estado HTTP se conservan para que el canal lo trate
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (.NET) | Generación y comparación de las muestras |
| Unidad (JVM) | Paridad de cada muestra; campos desconocidos; `ContentHash`; fechas |

## Notas de diseño
- Las muestras son la fuente de verdad compartida; si el protocolo sube de versión, se añade `protocol-v2/` sin tocar las de v1.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
