---
id: 0145
titulo: Resolver conflictos de nombre al crear Versiones y consultar rutas para subir desde la PWA
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0004, ADR-0007]
depende_de: [0103, 0114, 0116, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: al subir desde la PWA, el conflicto de nombre se detecta antes de subir y se ofrece «nueva Versión» (por defecto), «mantener ambos» (`nombre (1).ext`) u «omitir», con la opción de aplicar lo mismo a todos; el servidor resuelve las carreras de forma segura con las reglas de conflicto de E2. Ver [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas) y [ADR-0028](../../docs/adr/0028-subida-interactiva-desde-la-pwa-por-tus.md).

## Alcance
- `CommitVersionRequest.NamePolicy` (`AddVersion` por defecto, `FailIfExists`, `CreateWithSuffix`) y `CommitVersionResult.Created.FinalName`, aditivos; Backup sigue con `AddVersion`.
- `FailIfExists` y `CreateWithSuffix` bajo el bloqueo del padre y con el *savepoint* y la restricción única de storage.md §6.5; `MaxSuffixAttempts` = 1000; regla de la extensión y recorte a 255 caracteres.
- `POST /api/nodes/{id}/path-lookup` con hasta 1000 rutas, `write` sobre el Nodo base (regla del `404`), estados `missing`, `file`, `folder`, `blocked` y `exists_hidden`, sobre una versión generalizada de `GetCurrentFilesAsync`. Con la **decisión del usuario D2 (2026-11-07, revisión del PR #12)**: cada ruta se recorre segmento a segmento y se corta en el primer segmento que es un Nodo sin `read` (`exists_hidden` para ese prefijo, sin evaluar los siguientes); además exige `write` en cada carpeta intermedia existente, y si falta también responde `exists_hidden` sin seguir.
- **`write` sobre el `File` existente** (**decisión del usuario D5, 2026-11-07**; cambio de contrato de E2, [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): en `CommitVersionAsync`, si el `File` ya existe, se autoriza `write` sobre él después de bloquearlo; si se deniega, `Denied`. Vale para todas las políticas y para el backup de E4 (`link` y subidas). Actualiza los tests de 0055, 0114 y 0116 que lo necesiten.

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

Escenario: path-lookup se corta en el primer segmento sin read
  Dado "pablo" con write en "Docs", la carpeta "Docs/privado" sin read para él y "Docs/privado/plan.txt"
  Cuando llama a path-lookup con ["privado/plan.txt", "privado/otro/x.txt"]
  Entonces las dos rutas responden exists_hidden sin datos y sin distinguir si "plan.txt" u "otro" existen

Escenario: path-lookup exige write en las carpetas intermedias
  Dado "pablo" con write en "Docs" y solo read en "Docs/fotos", que contiene "a.jpg"
  Cuando llama a path-lookup con ["fotos/a.jpg", "fotos/b.jpg"]
  Entonces las dos responden exists_hidden: no revela qué hay dentro de una carpeta en la que no puede escribir

Escenario: permiso denegado, deny write sobre el fichero existente
  Dado "Docs/a.txt" con una ACE de "pablo" Deny = write sobre el fichero y Allow = write sobre "Docs"
  Cuando se confirma una Versión de "a.txt" con el principal de "pablo" y AddVersion
  Entonces el resultado es Denied, no se crea ninguna Versión y se audita storage.access.denied

Escenario: permiso denegado en un backup sobre un fichero con deny write
  Dado el Dispositivo de "pablo" con un Job cuyo destino está en el Espacio "Fotos familia" de "lucia" (donde "pablo" escribe por ACL, no como propietario), un "a.txt" ya copiado y una ACE de "pablo" Deny = write sobre "DeviceRoot/Origen/a.txt"
  Cuando una Ejecución clasifica "a.txt" con un contenido nuevo (link o upload) y se confirma
  Entonces la entrada termina en denied, el informe la cuenta en errorsByCode y la Versión actual no cambia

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
- **Qué se revela** (D2): solo la existencia de hijos directos de carpetas en las que el principal tiene `write`, lo mismo que `409 name_conflict` en E2. `CreateWithSuffix` busca el sufijo solo en el padre, que exige `write`; su `FinalName` deja deducir cuántos `nombre (n)` ocupados hay en esa carpeta: es el mismo nivel de información y se documenta como límite aceptado (storage.md §12.6).
- D5 afecta al owner y al admin asignado igual que a cualquiera, pero son inmunes a `deny` (ADR-0023), así que en la práctica solo limita a quien escribe por ACL, a Tokens y a Dispositivos.
- Una Versión más antigua que la actual con `AddVersion` sigue la regla de E2 y queda como no actual ([Q89](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
