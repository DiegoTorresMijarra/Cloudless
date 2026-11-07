---
id: 0174
titulo: Probar los intercalados de concurrencia de la subida interactiva
epica: E5 PWA
tipo: test
tamaño: M
adrs: [ADR-0028, ADR-0004, ADR-0017]
depende_de: [0129, 0134, 0143, 0147]
estado: pendiente
---

## Contexto
La subida interactiva comparte staging, GC y contadores con los backups, sin reserva de cuota, y resuelve los conflictos de nombre al crear la Versión. Hay que demostrar los intercalados I9–I16 de [ingest.md §12.6](../../docs/modules/ingest.md#126-intercalados-de-concurrencia) y que nunca se supera la cuota ni se pierde una Versión confirmada.

## Alcance
- Tests de integración con PostgreSQL, FileSystem, el cliente tus de pruebas con un bearer `Pwa` y ganchos de pausa en la finalización: I9 (reserva de un backup entre la comprobación previa y el commit), I10 (papelera del destino), I11 (destino movido a otro Espacio), I12 (Blob en `Deleting` por el GC), I13 (dos subidas con el mismo nombre en las tres políticas), I14 (ACE revocada), I15 (Sesión revocada a mitad) e I16 (`MaxFileBytes` bajado a mitad).
- Extensión del modelo de propiedades de 0129 con subidas interactivas sin reserva: tras cualquier secuencia, `UsedBytes + ReservedBytes ≤ QuotaBytes` en todo contador con cuota, y toda Versión confirmada es legible.

## Fuera de alcance
- Movimiento entre Espacios con el resto (0173).

## Criterios de aceptación
```gherkin
Escenario: una reserva de backup gana a la subida interactiva
  Dado un Espacio con cuota 10 GB y 8 GB usados, y una subida interactiva de 1,5 GB que pasó la comprobación previa
  Cuando una Ejecución de backup reserva 1 GB antes de que la subida termine
  Entonces la subida termina Failed(quota_exceeded), su staging se borra y el Espacio no supera la cuota

Escenario: mismo nombre a la vez con mantener ambos
  Dado "foto.jpg" existente y dos subidas de "foto.jpg" con CreateWithSuffix que terminan a la vez
  Cuando se finalizan
  Entonces se crean "foto (1).jpg" y "foto (2).jpg"

Escenario: error, el GC borra el Blob con ese hash
  Dado un Blob en Deleting con el hash de la subida
  Cuando la subida termina
  Entonces queda PendingRetry con el staging conservado y, cuando el GC termina, POST …/finalize crea la Versión

Escenario: permiso denegado, Sesión revocada a mitad
  Dado una subida en curso de "lucia"
  Cuando se revoca su Sesión
  Entonces el siguiente PATCH responde 401 y la subida caduca por inactividad sin crear Versión

Escenario: propiedad de cuota con subidas interactivas
  Dado el modelo de 0129 con operaciones de subida interactiva añadidas
  Cuando se ejecutan las secuencias generadas
  Entonces ningún contador con cuota supera la cuota y toda Versión confirmada es legible
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | I9–I16 y la propiedad, con `DC_PROPERTY_CASES` para más casos a mano |

## Notas de diseño
- Usa los ganchos de pausa de 0134 y el modelo de 0129.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
