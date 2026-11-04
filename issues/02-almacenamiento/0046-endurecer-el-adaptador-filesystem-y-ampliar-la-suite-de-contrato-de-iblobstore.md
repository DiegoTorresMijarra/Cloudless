---
id: 0046
titulo: Endurecer el adaptador FileSystem de IBlobStore y ampliar su suite de contrato
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0005, ADR-0017, ADR-0004]
depende_de: [0001, 0043]
estado: pendiente
---

## Contexto
El spike S1 (issue 0001) define `IBlobStore`, su suite de contrato y un adaptador FileSystem mínimo. E2 lo usa como almacén por defecto en tests y en el despliegue mínimo, y el GC y las subidas concurrentes exigen garantías que la suite inicial no comprueba. Ver [storage.md §3.2 y §4](../../docs/modules/storage.md#32-iblobstore-adr-0005).

## Alcance
- Suite de contrato (`tests/Contracts`) ampliada con: dos `PutAsync` concurrentes del mismo hash dejan un objeto íntegro; un `PutAsync` interrumpido (cancelación a mitad) no deja un objeto visible ni corrupto; `ExistsAsync` no ve objetos a medio escribir; `DeleteAsync` mientras otro lector tiene abierto el flujo no corrompe la lectura en curso (o falla de forma limpia, según el motor); `ListAsync` durante escrituras no devuelve hashes parciales; lectura por rango en los bordes (primer byte, último byte, rango fuera del tamaño).
- Adaptador FileSystem: escritura en fichero temporal del mismo directorio + `fsync` + renombrado atómico; diseño `blobs/{hh}/{hh}/{hash}` bajo `Storage:BlobStore:FileSystem:RootPath`; limpieza de temporales huérfanos al arrancar; `ListAsync` ignora temporales.
- Registro del adaptador en el Host cuando `Storage:BlobStore:Provider = FileSystem` (ajuste de 0043).

## Fuera de alcance
- Adaptador S3 de producción (0047). Cifrado (ADR-0014, fuera del MVP en el servidor salvo LUKS/SSE).
- Cambiar la firma del puerto (ADR-0005).

## Criterios de aceptación
```gherkin
Escenario: la suite ampliada pasa con FileSystem
  Dado el adaptador FileSystem sobre un directorio temporal
  Cuando se ejecuta la suite de contrato completa
  Entonces todas las pruebas pasan

Escenario: escritura interrumpida
  Dado un PutAsync de 50 MB que se cancela a mitad
  Cuando se consulta ExistsAsync y ListAsync para ese hash
  Entonces el hash no existe y no aparece en el listado

Escenario: temporales huérfanos al arrancar
  Dado un fichero temporal de una escritura anterior interrumpida en el directorio de Blobs
  Cuando arranca el adaptador
  Entonces el temporal se elimina y no aparece en ListAsync

Escenario: Blob inexistente
  Dado un hash válido que no está en el almacén
  Cuando se llama a OpenReadAsync
  Entonces el resultado es el "no encontrado" acordado en la pregunta P1 del issue 0001

Escenario: ruta raíz no escribible
  Dado Storage:BlobStore:FileSystem:RootPath sin permisos de escritura
  Cuando arranca el Host
  Entonces el arranque falla con un mensaje que nombra la ruta

# Sin principal: el caso de permiso denegado no aplica a este issue.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite ampliada heredada por FileSystem (y, sin cambios, por S3 en 0047) |
| Integración | Arranque del Host con el adaptador FileSystem; limpieza de temporales |

## Notas de diseño
- Se mantiene la propuesta P1/P2 de 0001 hasta que S1 concluya; si S1 cambia el puerto, se registra en un ADR nuevo que complemente a ADR-0005 y se ajustan 0046, 0057 y 0063 (decisión del usuario en [Q46](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta con esa condición).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
