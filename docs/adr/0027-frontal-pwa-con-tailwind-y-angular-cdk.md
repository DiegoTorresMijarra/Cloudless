# ADR-0027: Frontal de la PWA con Tailwind CSS y Angular CDK, i18n preparado y service worker solo para el armazón

- Estado: Aceptado
- Fecha: 2026-11-07
- Complementa a [ADR-0003](0003-stack-tecnologico.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0003](0003-stack-tecnologico.md) fija una PWA Angular servida por el servidor, instalable y empaquetada también en el APK con Capacitor ([ADR-0010](0010-agente-android-capacitor.md)). No dice con qué se construye la interfaz (librería de componentes o estilos propios), qué guarda el service worker, en qué idiomas se publica ni qué nivel de accesibilidad se exige. E1 y E3 ya especificaron pantallas (issues 0035–0038 y 0095) sin fijarlo, y E5 añade el grueso de la interfaz: explorador, Versiones, papelera, administración por rol, Jobs y Ejecuciones.

El usuario lo decidió en la entrevista de E5 (2026-11-07). Este ADR lo registra.

## Opciones consideradas
- **A.** Una librería de componentes completa (Angular Material, PrimeNG…).
- **B. Tailwind CSS sin librería de componentes, con el Angular CDK** para lo que no conviene escribir a mano: tablas y listas virtuales, overlays (diálogos, menús), arrastrar y soltar y accesibilidad (gestión del foco, anuncios para lectores de pantalla).
- **C.** CSS propio sin utilidades ni CDK.

## Decisión
**Opción B.**
- **Estilos**: Tailwind CSS. Componentes propios en `src/app/shared/ui` construidos sobre el **Angular CDK** (`@angular/cdk`: `ScrollingModule`, `Overlay`, `Dialog`, `DragDrop`, `A11yModule`). Sin otra librería de componentes. Se aplica también a las pantallas aún no implementadas de E1 y E3 (0035–0038 y 0095).
- **Service worker**: cachea solo el **armazón de la aplicación** (HTML, JS, CSS, fuentes e iconos del build) para que sea instalable y arranque rápido. **No** cachea respuestas de la API ni contenido de ficheros (sin `dataGroups`, y los patrones de recursos del build no pueden coincidir con rutas de la API). Sin conexión, la PWA muestra «sin conexión».
- **Idioma**: solo **español** en el MVP, con la internacionalización de Angular preparada (`@angular/localize`; los textos en ficheros de traducción, sin cadenas sueltas en las plantillas).
- **Accesibilidad**: diseño responsive pensado primero para el móvil (la PWA va también dentro del APK). Objetivo **WCAG 2.1 AA básico**: uso completo con teclado, foco visible y contraste suficiente, comprobado con **axe** (`@axe-core/playwright`) en los E2E de Playwright. Tema claro y oscuro según la preferencia del sistema (`prefers-color-scheme`).
- Dependencias que este ADR aprueba: `tailwindcss` (y su integración con el build de Angular), `@angular/cdk`, `@angular/localize` y `@axe-core/playwright` (solo en `tests/E2E`). Cualquier otra dependencia de la PWA se plantea como pregunta (por ejemplo, el cliente tus: [Q85](../research/04-handoff-especificador.md#preguntas-abiertas)).

## Consecuencias
- Positivas:
  - Interfaz ligera y a medida, sin el peso ni el estilo impuesto de una librería completa; el CDK aporta lo difícil (virtualización, overlays, foco).
  - Un service worker sin datos no puede servir información de otro usuario ni contenido revocado tras cerrar sesión.
  - La traducción futura no exige tocar las plantillas.
- Negativas:
  - Hay que construir y mantener los componentes básicos (botón, diálogo, menú, tabla, avisos, formularios) con su accesibilidad.
  - Sin datos en caché, la PWA no funciona sin conexión más allá del aviso.
- Implementación: [docs/modules/pwa.md](../modules/pwa.md) e issue [0152](../../issues/05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md); los issues 0035–0038 y 0095 recogen la tecnología en sus notas de diseño.
