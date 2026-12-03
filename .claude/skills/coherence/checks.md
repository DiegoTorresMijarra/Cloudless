# Checks de Device Cloud para `/coherence`

Capa propia del proyecto. La skill la lee junto a `CLAUDE.md`. Para llevar la skill a otro proyecto, reescribe solo este fichero.

## Fuentes y orden de autoridad
1. `docs/research/00-contexto-y-requisitos.md`: requisitos y decisiones del usuario.
2. `docs/adr/`: ADR en MADR. El estado está en su línea `Estado:`. Un ADR aceptado no se edita: se sustituye o se complementa con otro.
3. `docs/research/03-arquitectura-propuesta.md`: módulos, modelo de datos y flujos.
4. `docs/research/01-glosario.md`: vocabulario obligatorio.
5. `docs/research/04-handoff-especificador.md`: tabla de preguntas abiertas (solo las no resueltas). Las nuevas se añaden ahí; al resolverse se marcan `~~Qn~~ **Resuelta** (fecha, PR #N)` y se mueven a `docs/research/05-preguntas-resueltas.md`, una por ancla (`#qNN`), donde se consultan por id.
6. `docs/modules/*.md`: documento técnico por módulo, con sus secciones «Ampliaciones de EN».
7. `issues/NN-*/NNNN-*.md`: issues con frontmatter (`id`, `epica`, `tamaño`, `adrs`, `depende_de`, `estado`) y 7 secciones, con escenarios Gherkin y la tabla «Tests requeridos».
8. `issues/README.md`, `docs/roadmap.md` y `docs/README.md`: índices y estados.
9. `docs/prompts/epica-NN.md` (registro de decisiones de cada épica) y `docs/prompts/implementacion-local-eN.md` (fases, prerrequisitos y spikes).
10. Código: `src/`, `tests/`, `deploy/` y `.github/`.

Si dos fuentes se contradicen, manda la de mayor autoridad salvo que la de menor sea una decisión posterior del usuario documentada (registro de la épica o pregunta resuelta). En ese caso el hallazgo es una «decisión no propagada».

## Checks propios
- **Palabra prohibida**: «bucket». En prosa se dice «contenedor del motor» (el contenedor físico del almacén de Blobs, glosario) o «contenedor del proveedor» (réplica); nunca «bucket» para un Espacio (decisión del usuario D6, [Q140](../../../docs/research/05-preguntas-resueltas.md#q140)). Cualquier otro uso es un hallazgo menor. Se admiten:
  - `S3.Bucket` (y `Storage:BlobStore:S3:Bucket`) como identificador de configuración del adaptador S3, siempre entre comillas de código;
  - las citas históricas: ADR aceptados (ADR-0004, ADR-0019), el requisito original del usuario en `docs/research/00-contexto-y-requisitos.md` (fila «"Bucket"») y `docs/research/02-investigacion-tecnologias.md`, incluidos los títulos de sus fuentes;
  - los textos que prohíben la palabra (prompts, agentes, skills y este fichero).
- **ADR sustituidos**: busca citas a ADR con estado `Sustituido` (p. ej. ADR-0011 → ADR-0031) en issues y módulos que no lo mencionen como sustituido.
- **ADR en `Propuesto` que ya se implementan**: hallazgo de estado, normalmente menor.
- **Preguntas resueltas no aplicadas**: para cada `~~Qn~~` del ámbito, comprueba que lo decidido aparece en los ficheros que lista su columna «Afecta a».
- **Issues**: 7 secciones, tamaño S o M, `depende_de` solo hacia números menores y existentes, sin ciclos (se aceptan las excepciones de orden documentadas: 0300, 0398→0373, 0178→0143, 0258→0257, 0322→0323 y 0396→0398, y la de épica 0073→0060); el issue aparece en `issues/README.md` y en el rango de su épica en el roadmap.
- **Contratos entre módulos**: eventos (tablas «Eventos» de cada módulo, con su productor y sus consumidores), fachadas `Contracts`, rutas REST, tools MCP, operaciones aprobables (`approvals.md`), tipos de aviso (`notifications.md`), ajustes (`settings.md`) y códigos de error.
- **Sesiones y permisos**: Sesiones `Pwa`, `Device` y `OAuthClient`; las bases de superadmin y admin solo en `Pwa` (ADR-0025); la REST cerrada a `Device` salvo sus rutas propias (0217, ADR-0039, ADR-0041); los Tokens `dc_ai_` solo en `/mcp`.
- **Secretos**: el catálogo de exclusiones del volcado (ADR-0042) y los secretos protegidos con Data Protection (ADR-0046).
- **Spikes**: S1 (0001, 0002), S2 (0003, 0004), S3 (0005, 0006), S4 (0007, 0008) y Takeout (0009, 0010). Comprueba que lo que depende de ellos lo declara y que los prompts de implementación coinciden.
- **Propuestas locales**: las cifras elegidas por un agente deben estar marcadas como «propuesta local» de forma coherente en todos los sitios donde aparecen.
- **Código** (si la profundidad lo incluye): los trailers `Issue:` de los commits frente al estado de los issues; los escenarios Gherkin frente a los tests; las reglas de `tests/Architecture.Tests`.

## Quién ejecuta cada tipo de corrección (para el plan de acción)
- Documentación, ADR, issues y handoff: el agente `especificador` (Opus) en una rama y un PR; los cambios pequeños, a mano en la sesión.
- Código: la skill `/pm` con los workers `impl-*`.
- Política de integración: sin bloqueantes, CI en verde sobre el mismo commit y diff verificado; squash con `--match-head-commit`.

## Dónde guardar el informe (solo si el usuario lo pide)
- Fichero: `docs/coherencia/AAAA-MM-DD-<ámbito-en-kebab>.md`, en su propio PR.
- O un Artifact privado.
