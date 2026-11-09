---
id: 0159
titulo: Arrastrar ficheros y carpetas al explorador y resolver los conflictos de nombre antes de subir
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0027, ADR-0004]
depende_de: [0145, 0158]
estado: pendiente
---

## Contexto
Decisiones del usuario: la subida permite arrastrar ficheros y carpetas; la PWA detecta el conflicto de nombre antes de subir y ofrece «nueva Versión» (por defecto), «mantener ambos» (`nombre (1).ext`) u «omitir», con la opción de aplicar lo mismo a todos; el servidor resuelve las carreras. Ver [pwa.md §5.1](../../docs/modules/pwa.md#51-flujo) y [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas).

## Alcance
- Zona de soltar sobre la carpeta abierta: ficheros y carpetas (`webkitGetAsEntry` con `readEntries` en bucle); botón «Subir carpeta» (`webkitdirectory`) como alternativa sin arrastrar.
- Rutas relativas para las subidas de carpetas; carpetas vacías creadas con `POST /api/nodes/{id}/folders` por niveles.
- `POST /api/nodes/{id}/path-lookup` por lotes de 1000 y diálogo de conflictos con las opciones de la tabla de pwa.md §5.1 según el estado (`file`, `folder`, `blocked`, `exists_hidden`), «Nueva Versión» por defecto y la casilla «Aplicar a todos los conflictos».
- Política enviada por fichero (`FailIfExists`, `AddVersion`, `CreateWithSuffix`) y omitidos sin registrar.
- Tras subir: nombre final si cambió; `name_conflict` al final vuelve al diálogo. Con «Nueva Versión», lo subido **siempre** queda como la Versión actual, aunque el fichero local sea más antiguo (decisión del usuario en [Q89](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, 2026-11-07; [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): **no** hay aviso «Se guardó como versión anterior» ni acción «Hacerla actual» (se quita lo que añadió N15 en la revisión del PR #12).

## Fuera de alcance
- Cliente tus y cola (0158).

## Criterios de aceptación
```gherkin
Escenario: arrastrar una carpeta con subcarpetas
  Dado "lucia" en "Docs" y una carpeta local "Viaje" con "dia1/a.jpg", "dia2/b.jpg" y la subcarpeta vacía "pendiente"
  Cuando la arrastra a la lista
  Entonces se crean "Viaje/dia1/a.jpg", "Viaje/dia2/b.jpg" y la carpeta vacía "Viaje/pendiente"

Escenario: conflictos con aplicar a todos
  Dado "Docs" con "a.pdf" y "b.pdf"
  Cuando "lucia" sube "a.pdf", "b.pdf" y "c.pdf", elige "Mantener ambos" en el primer conflicto y marca "Aplicar a todos"
  Entonces el diálogo no vuelve a aparecer y se crean "a (1).pdf", "b (1).pdf" y "c.pdf"

Escenario: nueva Versión por defecto
  Dado "Docs" con "informe.pdf"
  Cuando "lucia" sube otro "informe.pdf" y acepta la opción por defecto
  Entonces "informe.pdf" tiene una Versión más

Escenario: fichero más antiguo que el actual
  Dado "foto.jpg" con Versión actual más reciente que el fichero local
  Cuando "lucia" lo sube como "Nueva Versión"
  Entonces lo subido pasa a ser la Versión actual, la vista previa muestra el contenido nuevo y no aparece ningún aviso de "versión anterior" ni la acción "Hacerla actual"

Escenario: fichero más antiguo subido por quien no tiene restore
  Dado "pablo" con write y sin restore sobre "Fotos familia/foto.jpg", cuya Versión actual es más reciente que el fichero local
  Cuando "pablo" lo sube como "Nueva Versión"
  Entonces lo subido pasa a ser la Versión actual (no hace falta restore) y la que era la actual queda como no actual

Escenario: error, conflicto con una carpeta
  Dado "Docs" con la carpeta "notas"
  Cuando "lucia" sube un fichero llamado "notas"
  Entonces el diálogo solo ofrece "Mantener ambos" y "Omitir"

Escenario: permiso denegado, no se ofrece sobrescribir lo que no se ve
  Dado "pablo" con write en "Buzón" y sin read en "Buzón/oculto.txt"
  Cuando sube un "oculto.txt"
  Entonces el diálogo solo ofrece "Mantener ambos" y "Omitir", sin datos del fichero existente

Escenario: alternativa accesible a arrastrar
  Dado "lucia" usando solo el teclado
  Cuando usa "Subir carpeta" y resuelve un conflicto en el diálogo
  Entonces todo es alcanzable con el teclado y axe no informa de infracciones serious ni critical en el diálogo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Recorrido de carpetas arrastradas (lector simulado con varias tandas de `readEntries`), tabla de decisión de conflictos, «aplicar a todos» |
| E2E (Playwright) | Los escenarios (arrastrar con `DataTransfer` sintético y con `setInputFiles` para carpetas) |

## Notas de diseño
- Con `exists_hidden` no se ofrece «Nueva Versión» (decisión local, pwa.md §5.1).
- Una carpeta local con miles de ficheros se registra en lotes; el diálogo de conflictos aparece una vez por lote de consulta.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
