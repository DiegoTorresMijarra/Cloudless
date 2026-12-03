# Device Cloud

Nube autoalojada para dispositivos (Android, Windows, Linux) que corre en un servidor doméstico (portátil NAS). Backup incremental programado, versionado, árbol de carpetas y dispositivos con permisos, export a discos externos, réplica opcional a nubes y gestión por IA vía MCP.

El proyecto está en **fase de especificación**. Antes de hacer nada, lee `docs/README.md`.

## Fuentes de verdad (en este orden)
1. `docs/research/00-contexto-y-requisitos.md`: requisitos y decisiones del usuario.
2. `docs/adr/`: decisiones de arquitectura (MADR).
3. `docs/research/03-arquitectura-propuesta.md`: módulos, modelo de datos y flujos.
4. `docs/research/01-glosario.md`: vocabulario obligatorio.
5. `docs/research/04-handoff-especificador.md`: fases, spikes, épicas y preguntas abiertas.
6. `docs/research/05-preguntas-resueltas.md`: preguntas resueltas, con un ancla por id (`#qNN`); se consultan por id, no enteras.

Si dos fuentes se contradicen, no elijas tú: añade una pregunta abierta y pregunta al usuario.

## Reglas de trabajo
- **Pregunta antes de producir.** Al empezar una fase, lee la documentación y lista tus dudas antes de escribir ficheros. El usuario prefiere resolver dudas antes de pasar a la acción.
- **Una fase por sesión.** No empieces la siguiente fase ni la siguiente épica sin que el usuario haya aprobado el PR de la actual.
- **No reabras decisiones en silencio.** Si discrepas de un ADR, añade la duda a la tabla de preguntas abiertas de `04-handoff-especificador.md` y sigue con lo demás; cuando se resuelve, la pregunta se mueve a `05-preguntas-resueltas.md`. Un ADR aceptado nunca se edita para cambiar la decisión: se crea uno nuevo con `Sustituye a ADR-XXXX` y el antiguo pasa a `Sustituido por ADR-YYYY`.
- **Decisiones propias, siempre visibles.** Toda decisión que tomes sin que esté en la documentación va en la descripción del PR, en una sección "Decisiones tomadas por el agente".
- **Vocabulario**: usa los términos del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Destino…). No inventes sinónimos.
- **Idioma**: documentación, issues, ADRs y descripciones de PR en español. Código, identificadores, nombres de proyectos y mensajes de commit en inglés.
- **Commits**: Conventional Commits (`feat:`, `docs:`, `chore:`, `test:`…).

## Reglas de arquitectura (resumen de ADR-0002)
- Monolito modular hexagonal. Por módulo: `Domain`, `Application` (casos de uso y puertos) e `Infrastructure`.
- El dominio no referencia infraestructura ni frameworks web.
- Los adaptadores de entrada (REST, tus, MCP, planificador) solo llaman a casos de uso.
- Los módulos se comunican por interfaces públicas o eventos de dominio en proceso; nunca por internals de otro módulo.
- Las reglas de dependencia se verifican con tests de arquitectura.
- Toda integración externa es un adaptador de un puerto y tiene su suite de tests de contrato (ADR-0017).

## Stack
.NET 10 · ASP.NET Core Minimal APIs · EF Core + PostgreSQL · Angular PWA · Capacitor 8 + plugin Kotlin · .NET Worker Service · SeaweedFS o RustFS (pendiente de spike, ADR-0005) · OpenIddict · SDK MCP oficial de C# · tus · Testcontainers · Playwright.

## Entorno cloud
- El setup script del entorno instala .NET 10 y la CLI de Angular, y descarga las imágenes de Docker (`docs/setup/cloud-setup.sh`).
- Docker está disponible: los tests de integración con Testcontainers se ejecutan directamente en la sesión.
- Los spikes S3 (Android en dispositivo real) y S4 (disco USB en el portátil) **no** se pueden ejecutar en la nube. Prepara su código e instrucciones y deja la ejecución y medición al usuario.

## Formato de los entregables
- Issues: `issues/<NN-epica>/NNNN-titulo-en-kebab.md` siguiendo `docs/templates/issue.md`.
- Documento técnico por módulo: `docs/modules/<modulo>.md`.
- ADRs nuevos: `docs/adr/NNNN-titulo.md` en formato MADR, y actualiza la tabla de `docs/README.md`.
