# ADR-0021: Política de versionado por Espacio con override por carpeta

- Estado: Propuesto
- Fecha: 2026-11-04
- Complementa a [ADR-0004](0004-versionado-en-dominio-cas.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0004](0004-versionado-en-dominio-cas.md) sitúa el versionado en el dominio y fija una "retención por espacio (máximo de versiones y/o días)". La decisión del usuario recogida en [Q7](../research/04-handoff-especificador.md#preguntas-abiertas) fija los valores por defecto: 10 versiones o 90 días (lo que se cumpla antes) y papelera de 30 días, editables por Espacio.

Al especificar E2 ([storage.md §2.5](../modules/storage.md#25-política-de-versionado-retención-y-herencia)) el usuario precisó ese modelo ([Q39](../research/04-handoff-especificador.md#preguntas-abiertas)):
- Algunas carpetas necesitan una política distinta de la del resto de su Espacio (p. ej. una carpeta de documentos con más historial o una de capturas temporales sin versionado).
- La retención no puede dejar un `File` sin contenido.
- Hace falta poder desactivar el versionado.

ADR-0004 no recoge nada de esto. Este ADR lo registra sin editar ADR-0004.

## Opciones consideradas
- **A.** Solo política por Espacio (lectura literal de ADR-0004 y Q7).
- **B. Política por Espacio con override por carpeta heredado por el subárbol**, con el mismo mecanismo de `NodeClosure` que usará la ACL (ADR-0007).
- **C.** Política por Nodo sin herencia (cada carpeta o `File` con su propia política).

## Decisión
**Opción B.**
- **Política de versionado** = `(Enabled, MaxVersions?, MaxAgeDays?)`. Amplía la Política de retención del glosario con un interruptor de versionado. `MaxVersions` y `MaxAgeDays` admiten null (sin límite por ese criterio), con los rangos de [storage.md §2.5](../modules/storage.md#25-política-de-versionado-retención-y-herencia). Por defecto: activada, 10 Versiones, 90 días (lo que se cumpla antes), editable por Espacio (Q7).
- **Override por carpeta**: un `Folder` o `DeviceRoot` puede fijar su propia política, que **heredan todos los Nodos de su subárbol**. La política efectiva de un `File` es la del ancestro más cercano con override; si no hay ninguno, la del Espacio. El override sustituye la política completa, no campo a campo.
- **La Versión actual nunca se purga por retención.** La retención (10 Versiones / 90 días por defecto) solo se aplica a las Versiones **anteriores**. La Versión actual solo desaparece en estos casos: cuando el `File` va a la Papelera y esta se vacía o caduca; cuando se elimina el Espacio que la contiene; o cuando, sin versionado, la reemplaza una Versión nueva (punto siguiente).
- **Sin versionado** (`Enabled = false`), la nueva Versión **reemplaza** a la actual: la anterior se elimina y su Blob queda para el GC tras el periodo de gracia (ADR-0004).
- **Cómputo de los días** (*propuesta pendiente de [Q40](../research/04-handoff-especificador.md#preguntas-abiertas), no decidida*): los 90 días se cuentan desde que la Versión **deja de ser la actual** (`SupersededAt`), no desde su subida. Si se contaran desde la subida, un fichero que no cambia en un año perdería su Versión anterior en cuanto se modificara. Si el usuario elige otra cosa en Q40, este punto se ajusta antes de aceptar el ADR; una vez aceptado, haría falta un ADR nuevo.
- La caducidad de la **Papelera** (`TrashDays`, 30 días por defecto) sigue siendo solo por Espacio, sin override por carpeta.

## Consecuencias
- Positivas:
  - Cada carpeta puede tener la retención que necesita sin crear Espacios artificiales.
  - Ninguna regla de retención deja un `File` sin contenido.
  - La herencia reutiliza `NodeClosure`, que E3 necesita igualmente para la ACL.
- Negativas:
  - Calcular la política efectiva exige recorrer los ancestros (una consulta por `NodeClosure`, cacheable).
  - Mover un subárbol bajo una carpeta con una política más estricta puede purgar Versiones en la siguiente pasada. Por eso la API pide confirmación explícita (storage.md §2.5 y §6.4).
  - Hay que explicar en la PWA (E5) de dónde se hereda la política de cada carpeta.
- Implementación: issues [0042](../../issues/02-almacenamiento/0042-modelar-versiones-politica-de-versionado-y-cuotas-en-el-dominio.md), [0059](../../issues/02-almacenamiento/0059-configurar-la-politica-de-versionado-por-espacio-y-por-carpeta.md) y [0060](../../issues/02-almacenamiento/0060-programar-los-trabajos-de-mantenimiento-y-aplicar-la-retencion.md).
