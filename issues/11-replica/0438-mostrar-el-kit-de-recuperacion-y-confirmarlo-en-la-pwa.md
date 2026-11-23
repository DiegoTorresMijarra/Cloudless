---
id: 0438
titulo: Mostrar el kit de recuperación una sola vez en la PWA y confirmar que se ha guardado
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0043, ADR-0027]
depende_de: [0437]
estado: pendiente
---

## Contexto
Decisión del usuario: la clave se entrega una sola vez al superadmin como kit (texto y QR), con confirmación de que la ha guardado. Ver [pwa.md §19.3](../../docs/modules/pwa.md#193-kit-de-recuperación).

## Alcance
- Pantalla completa tras el alta, con el kit que trae la **misma respuesta** del alta (sin pedir otra contraseña): texto monoespaciado, QR (SVG del servidor como imagen, sin `[innerHTML]`), «Descargar .txt», «Copiar», «Imprimir», aviso de entrega única y de clave perdida, **grupo 10** resaltado y campo para escribirlo (no el bloque de suma de control).
- Salida sin confirmar con diálogo de explicación; en `PendingKit` (respuesta del alta perdida), «Generar una clave nueva» con contraseña y, después, «Descarta cualquier copia del kit anterior: ya no sirve».
- «Comprobar mi kit» en el detalle del Destino: pegar o subir un kit y ver si corresponde, sin que se muestre la clave.
- El kit solo en memoria del componente; se borra al confirmar o salir; nunca en `localStorage`, `sessionStorage`, el *service worker* ni la consola.
- «Cambiar la clave» en el detalle de un Destino `Active`: guía de rotación (Destino nuevo con los mismos vínculos y baja del antiguo cuando termine) sin mostrar la clave actual.
- axe en claro y oscuro; el texto del kit se puede leer con lector de pantalla.

## Fuera de alcance
- Generación y entrega en el servidor (0405).

## Criterios de aceptación
```gherkin
Escenario: guardar y confirmar
  Dado el alta recién hecha
  Cuando el superadmin descarga el .txt y escribe el último grupo
  Entonces el Destino pasa a Active y la pantalla ya no muestra el kit

Escenario: grupo equivocado
  Cuando escribe otro grupo
  Entonces ve «El grupo no coincide con el de la clave»

Escenario: salir sin confirmar
  Cuando intenta salir
  Entonces ve el diálogo que explica que el Destino no replicará

Escenario: nada persistido
  Cuando se inspecciona el almacenamiento del navegador y la consola durante y después de la pantalla
  Entonces la clave no aparece

Escenario: permiso denegado
  Dado un admin en la PWA
  Cuando navega a la pantalla del kit de un Destino
  Entonces ve «No tienes acceso» y la PWA no pide el kit

Escenario: una sola contraseña
  Cuando el superadmin da de alta un Destino
  Entonces la PWA pide la contraseña una vez y muestra el kit de la respuesta del alta

Escenario: comprobar mi kit
  Cuando sube un kit guardado del Destino
  Entonces ve «Este kit corresponde a este destino» sin que se muestre la clave

Escenario: volver más tarde
  Dado un Destino PendingKit con el kit ya entregado
  Cuando el superadmin abre su detalle
  Entonces ve «Regenerar la clave» y no el kit
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Ciclo de vida del componente y borrado del kit |
| E2E | Lo cubre 0446 |

## Notas de diseño
- El QR viene del servidor ([Q129](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); la PWA no añade dependencias.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
