---
id: 0257
titulo: Medir la app en el móvil real con la lista de comprobación de S3 y ajustar las propuestas locales (se ejecuta en local)
epica: E7 App Android
tipo: test
tamaño: S
adrs: [ADR-0010, ADR-0012, ADR-0033]
depende_de: [0006, 0255]
estado: pendiente
---

## Contexto
Decisión del usuario: las medidas de batería, Doze y límites de servicios en primer plano se hacen en el móvil real del usuario, con una lista de comprobación. **Este issue lo ejecuta el usuario** en su móvil; el agente prepara las instrucciones. Lista en [app-android.md §16.1](../../docs/modules/app-android.md#161-lista-de-comprobación-en-el-móvil-real).

## Alcance
- Ejecutar los 8 puntos de §16.1 con la app de E7 en al menos un móvil con Android 15 o posterior, con y sin exención de batería, con el material de `spikes/s3-android/`.
- Anotar los resultados en `docs/research/07-spike-s3-android.md` (que crea 0006), con el modelo y la versión.
- Ajustar `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes`, `TokenRequestTimeout`, `UseRootInodeIdentity` y, si hace falta, proponer cambios a `DeviceRefreshReuseLeeway` y a los límites de tus (0132) como preguntas abiertas.
- **Orden**: se ejecuta **después de 0258** (ajuste con la medición de 0006), aunque no lo declare en `depende_de`, porque la numeración solo admite dependencias a números menores (0258 se creó en la revisión del PR #16) **(excepción de orden documentada)**.

## Fuera de alcance
- Cambiar la estrategia de ADR-0010 sin pregunta.

## Criterios de aceptación
```gherkin
Escenario: primera copia grande
  Dado 5 GB en el móvil y «Copiar ahora» en Android 15
  Cuando termina
  Entonces el resultado anota tiempo, batería y que no se cortó a las 6 h, y el servidor tiene todos los hashes

Escenario: pauta sin exención durante 24 h
  Dado la app cerrada y sin exención
  Cuando pasan 24 h con cambios en el móvil
  Entonces el resultado anota cuántos tramos corrieron y cuánto avanzó en Doze

Escenario: ningún borrado indebido en el móvil real
  Dado un permiso SAF revocado, la tarjeta SD extraída y el almacenamiento de medios borrado entre dos Ejecuciones
  Cuando se ejecutan los Jobs
  Entonces ningún Nodo pasa a la papelera del servidor

Escenario: spike fallido o inconcluyente
  Dado un fabricante que mata el proceso de forma agresiva o medidas no reproducibles
  Cuando se redacta el resultado
  Entonces se documentan el modelo, la versión y las condiciones, se marca como inconcluyente y se añade una pregunta abierta en 04-handoff sin cambiar ADR-0010

Escenario: permiso denegado a la exención durante la prueba
  Dado el usuario rechaza la exención
  Cuando se mide la pauta
  Entonces la app sigue funcionando por tramos y el resultado lo anota
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Manual | Los 8 puntos de la lista en el móvil real |

## Notas de diseño
- Los cambios de cifras se hacen en `EngineSettings` y en app-android.md §15 en el mismo PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
