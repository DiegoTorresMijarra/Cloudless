# ADR-0030: Cliente tus de la PWA con `tus-js-client` detrás de la interfaz `TusUploader`

- Estado: Aceptado
- Fecha: 2026-11-07
- Complementa a [ADR-0027](0027-frontal-pwa-con-tailwind-y-angular-cdk.md) (no lo sustituye ni cambia su decisión) y a [ADR-0028](0028-subida-interactiva-desde-la-pwa-por-tus.md)

## Contexto y problema
[ADR-0028](0028-subida-interactiva-desde-la-pwa-por-tus.md) decide que la PWA sube los ficheros por tus a través de Ingest. [ADR-0027](0027-frontal-pwa-con-tailwind-y-angular-cdk.md) enumera las dependencias aprobadas para la PWA (`tailwindcss`, `@angular/cdk`, `@angular/localize` y `@axe-core/playwright`) y deja cualquier otra como pregunta; no aprueba ninguna biblioteca para tus en el navegador ([Q85](../research/04-handoff-especificador.md#preguntas-abiertas)).

Al especificar E5 se aplicó de forma provisional la opción conservadora: un cliente tus propio, sin dependencias, detrás de la interfaz `TusUploader`. El usuario resolvió Q85 el 2026-11-07 aprobando `tus-js-client`. Como ADR-0027 no la aprobaba y un ADR aceptado no se edita, la aprobación se registra en este ADR.

## Opciones consideradas
- **A.** Cliente tus propio, sin dependencias, detrás de `TusUploader` (la propuesta provisional).
- **B. `tus-js-client`** (licencia MIT, el cliente de referencia del protocolo tus) detrás de la misma interfaz `TusUploader`.

## Decisión
**Opción B** (decisión del usuario, 2026-11-07).
- Dependencia aprobada para la PWA: `tus-js-client`, fijada a una versión exacta en `package.json` y `package-lock.json`. Se añade a la lista de dependencias aprobadas de ADR-0027 sin editarlo.
- Se usa **solo detrás de la interfaz `TusUploader`** de `features/upload` ([pwa.md §5.3](../modules/pwa.md#53-cliente-tus)). Ningún otro código de la PWA importa `tus-js-client`. La cola de subidas no cambia.
- La forma de usarlo (opciones, reintentos, cabecera `Authorization` y lo que no se guarda en el navegador) está en [pwa.md §5.3](../modules/pwa.md#53-cliente-tus). Las reglas de [ADR-0027](0027-frontal-pwa-con-tailwind-y-angular-cdk.md) y de pwa.md siguen valiendo: el cliente no persiste nada en `localStorage` ni en `IndexedDB` y el access token solo vive en memoria.
- La PWA no calcula el SHA-256 de lo que sube; el hash del cliente sigue siendo opcional ([ADR-0028](0028-subida-interactiva-desde-la-pwa-por-tus.md), [Q93](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Consecuencias
- Positivas:
  - Cliente probado y mantenido para la reanudación, los reintentos y los trozos; menos código propio que mantener.
  - Si hiciera falta cambiarlo, basta con otra implementación de `TusUploader`, sin tocar la cola.
- Negativas:
  - Una dependencia más en la PWA, con sus actualizaciones y su revisión de seguridad.
  - Algunas respuestas propias del servidor de Device Cloud (`409 upload_in_progress` con `Location`, `Retry-After` en `429` y `503`, `401` con refresco del token) las tiene que tratar el adaptador con las extensiones de la biblioteca, porque la biblioteca no las conoce.
- Implementación: [pwa.md §5.3](../modules/pwa.md#53-cliente-tus) e issue [0158](../../issues/05-pwa/0158-subir-ficheros-con-un-cliente-tus-y-una-cola-de-subidas.md).
