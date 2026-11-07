---
id: 0145
titulo: Resolver conflictos de nombre al crear Versiones y consultar rutas para subir desde la PWA
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0004, ADR-0007]
depende_de: [0103, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: al subir desde la PWA, el conflicto de nombre se detecta antes de subir y se ofrece «nueva Versión» (por defecto), «mantener ambos» (`nombre (1).ext`) u «omitir», con la opción de aplicar lo mismo a todos; el servidor resuelve las carreras de forma segura con las reglas de conflicto de E2. Ver [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas) y [ADR-0028](../../docs/adr/0028-subida-interactiva-desde-la-pwa-por-tus.md).

## Alcance
- `CommitVersionRequest.NamePolicy` (`AddVersion` por defecto, `FailIfExists`, `CreateWithSuffix`) y `CommitVersionResult.Created.FinalName`, aditivos; Backup sigue con `AddVersion`.
- `FailIfExists` y `CreateWithSuffix` bajo el bloqueo del padre y con el *savepoint* y la restricción única de storage.md §6.5; `MaxSuffixAttempts` = 1000; regla de la extensión y recorte a 255 caracteres.
- `POST /api/nodes/{id}/path-lookup` con hasta 1000 rutas, `write` sobre el Nodo base (regla del `404`), estados `missing`, `file`, `folder`, `blocked` y `exists_hidden`, sobre una versión generalizada de `GetCurrentFilesAsync`.

## Fuera de alcance
- Registro y transferencia de la subida interactiva (0146, 0147). Diálogo de conflictos (0159).

## Criterios de aceptación
```gherkin
Escenario: mantener ambos elige el siguiente nombre libre
  Dado la carpeta "Docs" con "informe.pdf" e "informe (1).pdf"
  Cuando se confirma una Versión de "informe.pdf" con NamePolicy = CreateWithSuffix
  Entonces se crea el File "informe (2).pdf" y el resultado lleva FinalName "informe (2).pdf"

Escenario: extensiones y nombres con punto inicial
  Dado ".bashrc" y "archivo.tar.gz" existentes
  Cuando se confirman con CreateWithSuffix
  Entonces se crean ".bashrc (1)" y "archivo.tar (1).gz"

Escenario: dos mantener ambos a la vez
  Dado "foto.jpg" existente
  Cuando dos commits concurrentes de "foto.jpg" usan CreateWithSuffix
  Entonces se crean "foto (1).jpg" y "foto (2).jpg", nunca el mismo nombre dos veces

Escenario: error, el fichero apareció entre la comprobación y la subida
  Dado "nuevo.txt" que no existía al consultar
  Cuando otro usuario crea "nuevo.txt" y después se confirma con FailIfExists
  Entonces el resultado es NameConflict(file) y no se crea ninguna Versión

Escenario: consulta de rutas para detectar conflictos
  Dado "Docs" con "a.txt", la carpeta "fotos", el fichero "b" y "secreto.txt" con Deny = read para "pablo", y "pablo" con write en "Docs"
  Cuando "pablo" llama a POST /api/nodes/{Docs}/path-lookup con ["a.txt", "fotos", "b/c.txt", "nuevo.txt", "secreto.txt"]
  Entonces obtiene file (con tamaño y fecha), folder, blocked, missing y exists_hidden (sin datos), en ese orden

Escenario: permiso denegado sin write
  Dado "pablo" con solo read en "Docs"
  Cuando llama a POST /api/nodes/{Docs}/path-lookup
  Entonces responde 403 node_action_denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Generación del nombre con sufijo (tabla: con y sin extensión, punto inicial, punto final, 255 caracteres) |
| Integración | Los escenarios con PostgreSQL; concurrencia de `CreateWithSuffix` y de `FailIfExists` con hilos; la suite de 0055 sigue en verde con `AddVersion` |

## Notas de diseño
- **Consecuencia aceptada** (decisión local): quien tiene `write` en una carpeta sabe qué nombres existen en ella aunque no pueda leerlos; ya lo revelaba `409 name_conflict` en E2.
- Una Versión más antigua que la actual con `AddVersion` sigue la regla de E2 y queda como no actual ([Q89](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
