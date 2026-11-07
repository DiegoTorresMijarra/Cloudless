---
id: 0152
titulo: Crear la base de la interfaz con Tailwind, Angular CDK, i18n, accesibilidad y service worker solo para el armazón
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0003, ADR-0017]
depende_de: [0035]
estado: pendiente
---

## Contexto
Decisiones del usuario para E5 ([ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS sin librería de componentes, con el Angular CDK; el *service worker* cachea solo el armazón; solo español con i18n preparado; responsive pensado primero para el móvil; WCAG 2.1 AA básico comprobado con axe; tema claro y oscuro según el sistema. Este issue deja la base que usan todas las pantallas de E5 (y las de E1 y E3 aún no implementadas). Ver [pwa.md §2, §6, §10 y §12](../../docs/modules/pwa.md#2-arquitectura-del-frontal).

## Alcance
- Tailwind CSS y `@angular/cdk` (si 0035 no los instaló ya); paleta con contraste AA en tema claro y oscuro (`prefers-color-scheme`), anillo de foco visible y tamaño táctil mínimo.
- Componentes de `shared/ui` sobre el CDK: botón, campo de formulario con errores accesibles, diálogo y confirmación (`Dialog`, `FocusTrap`), menú (`Overlay`), aviso (*toast*) con `LiveAnnouncer`, lista y tabla virtuales (`ScrollingModule`), migas, formato de tamaños y fechas en `es`.
- `@angular/localize` con `messages.es.xlf`; ningún texto suelto en las plantillas.
- `core/http`: traducción de Problem Details por `code` con el catálogo de pwa.md §6 (texto para cada código de la lista), reglas de `401`, `404`, `409 confirmation_required`, `412`, `429`/`503` con reintento de lecturas.
- `ngsw-config.json` de pwa.md §10.1: grupo `assets` limitado a los recursos del build, sin `dataGroups`, `navigationUrls` sin la API; aviso de versión nueva.
- CSP de la PWA de pwa.md §12: `style-src 'self' 'unsafe-inline'` solo para estilos (el CDK y Angular los ponen en línea); scripts estrictos (`script-src 'self'`, sin `'unsafe-inline'` ni `'unsafe-eval'`) con Trusted Types y build sin scripts en línea (revisión del PR #12, N14).
- Test de estructura (Vitest) que falla si una plantilla usa `[innerHTML]`, si algún fichero usa `bypassSecurityTrust*`, si un componente importa `HttpClient` o si `features/*` se importan entre sí.
- En `tests/E2E`: `@axe-core/playwright` con un ayudante `expectNoA11yViolations(page)` (sin `serious` ni `critical`, WCAG 2.1 A y AA) y proyectos de escritorio y móvil, en tema claro y oscuro.

## Fuera de alcance
- Navegación por rol y aviso sin conexión (0153). Pantallas concretas (0154 y siguientes).

## Criterios de aceptación
```gherkin
Escenario: tema según el sistema y sin infracciones de accesibilidad
  Dado la página de componentes de ejemplo de la base (solo en desarrollo y E2E)
  Cuando Playwright la abre con colorScheme light y después dark
  Entonces cambia el tema y axe no informa de infracciones serious ni critical en ninguno

Escenario: diálogo accesible con teclado
  Dado un diálogo de confirmación abierto con el teclado
  Cuando se pulsa Tab repetidamente y después Escape
  Entonces el foco no sale del diálogo, Escape lo cierra y el foco vuelve al botón que lo abrió

Escenario: error del servidor traducido
  Dado una llamada que responde 409 con code name_conflict
  Cuando la PWA la recibe
  Entonces muestra el texto en español del catálogo y lo anuncia al lector de pantalla

Escenario: error, código desconocido
  Dado una respuesta 409 con code "algo_nuevo"
  Cuando la PWA la recibe
  Entonces muestra "Algo ha fallado (algo_nuevo)"

Escenario: el service worker no guarda datos de la API
  Dado la PWA instalada tras navegar por varias pantallas autenticadas
  Cuando se inspeccionan las cachés del service worker
  Entonces solo contienen recursos del build y ninguna URL bajo /api, /uploads ni /connect

Escenario: permiso denegado, la estructura prohíbe HTML sin escapar
  Dado un componente que usa [innerHTML]
  Cuando se ejecutan los tests unitarios
  Entonces el test de estructura falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Componentes de `shared/ui`, traducción de Problem Details (todos los códigos de pwa.md §6 tienen texto), test de estructura |
| E2E (Playwright) | Los escenarios; axe en los dos temas y en los dos proyectos |

## Notas de diseño
- Dependencias aprobadas por ADR-0027: `tailwindcss`, `@angular/cdk`, `@angular/localize` y `@axe-core/playwright`. Ninguna otra.
- La página de ejemplo de componentes solo se compila en desarrollo y en el build de E2E (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
