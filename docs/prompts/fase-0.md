# Prompt de arranque — Fase 0

Lánzalo en una sesión cloud nueva sobre `main`, **en modo plan** para la primera respuesta. Cuando hayas respondido a las dudas, cambia a un modo que permita editar y dile que continúe.

---

Usa el agente `especificador`.

Vamos a ejecutar **solo la Fase 0** de `docs/research/04-handoff-especificador.md`. Lee `CLAUDE.md`, `docs/README.md` y los documentos que indica.

**Objetivo de la Fase 0**
1. Crear la estructura de solución de `docs/research/03-arquitectura-propuesta.md` §2:
   - Proyectos .NET 10 vacíos que compilan, con las referencias entre proyectos que respetan la arquitectura hexagonal.
   - El proyecto Angular de la PWA vacío.
   - El agente PC vacío.
   - No crees aún el proyecto Android ni el plugin Kotlin.
2. Añadir tests de arquitectura (ADR-0002) que fallen si se rompe una regla de dependencia.
3. Crear la CI en GitHub Actions: build, tests unitarios y de arquitectura, y una etapa de integración con Testcontainers preparada para Docker-in-Docker.
4. Añadir `deploy/docker-compose.yml` con PostgreSQL y perfiles para SeaweedFS y RustFS.
5. Escribir los issues de los cinco spikes (S1–S5) y de la épica E0 en `issues/` con la plantilla `docs/templates/issue.md`. Para S3 y S4 indica qué parte se ejecuta en local y cómo medir.

**No hagas**: funcionalidad de negocio, issues de otras épicas ni cambios en los ADRs existentes.

**Primero**, antes de crear ningún fichero, devuélveme tus dudas numeradas con una respuesta por defecto para cada una. Cuando las resuelva, ejecuta, haz commit en una rama `phase-0/skeleton` y abre un PR con la descripción que pide el agente, incluida la sección "Decisiones tomadas por el agente".
