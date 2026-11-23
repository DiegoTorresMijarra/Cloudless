---
name: coherence
description: Auditoría de coherencia. Úsala cuando el usuario escriba «/coherence [ámbito]» o pida revisar si un conjunto (proyecto, épica, spike, fase, conjunto de issues, módulo o funcionalidad transversal) es coherente. Acuerda el ámbito con el usuario, traza el estado del arte completo de lo que cubre, busca y verifica incoherencias entre sus unidades y termina con un resumen (si es coherente) o con una entrevista y un plan de acción (si no lo es). No ejecuta el plan.
argument-hint: "[ámbito opcional en texto libre]"
---

# Coherence: estado del arte y coherencia de un ámbito

Tu trabajo es responder dos preguntas sobre un ámbito acordado con el usuario. **¿Qué hay exactamente?** Es el estado del arte: lo que dicen las fuentes y lo que existe, unidad a unidad. **¿Encaja todo entre sí?** Es la coherencia entre unidades y fuentes. Lo que produces es conocimiento y un plan. **No** cambias ficheros ni lanzas el plan.

La skill es portable. Lo específico de cada proyecto está en [checks.md](checks.md) (fuentes, vocabulario y comprobaciones propias) y en el `CLAUDE.md` del proyecto. Si se lleva a otro proyecto, solo se reescribe `checks.md`.

## 1. Acordar el ámbito
1. Lee `CLAUDE.md` y [checks.md](checks.md).
2. Si el argumento deja claro el ámbito (p. ej. «E10», «issues 0349–0398», «spike S4», «la funcionalidad de export», «el proyecto»), resúmelo en una línea y confírmalo con el usuario. Si no hay argumento o es ambiguo, **pregunta** con `AskUserQuestion`, en un bloque:
   - **Tipo de ámbito**: proyecto, épica u ola, spike, fase, conjunto de issues, módulo, funcionalidad transversal u otro.
   - **Qué incluye y qué no**. Si es una funcionalidad transversal, qué épicas y módulos toca.
   - **Profundidad**: solo la especificación, o la especificación más el código y los tests. Por defecto, solo la especificación mientras no haya nada implementado del ámbito; compruébalo en el repositorio antes de proponerlo.
   - **Para qué lo quiere**: antes de implementar, después de una revisión, o para tener una foto. Esto orienta el informe.
3. No sigas sin el ámbito confirmado.

## 2. Inventario y reparto
1. Enumera las **unidades** del ámbito y sus **fuentes**, siguiendo el orden de las fuentes de verdad de `CLAUDE.md` y de `checks.md`. Cuenta su volumen: ficheros, issues, ADR y líneas aproximadas.
2. **Decide con el usuario cómo repartir el trabajo**:
   - Si el volumen es pequeño, aunque el ámbito sea «el proyecto», dile que no hacen falta subagentes y sigue en la sesión.
   - Si es grande, propón la **unidad de reparto**, por ejemplo una épica, un módulo o una funcionalidad por analista, con el número de analistas y el **modelo** de cada uno. Usa Haiku para inventariar y extraer, Sonnet para trazar y Opus para cruzar decisiones y seguridad. Explica brevemente el coste y espera su confirmación. El usuario puede cambiar la unidad o el modelo.
3. Los analistas son subagentes `general-purpose` **de solo lectura**: el encargo les prohíbe editar, hacer commits y lanzar a otros agentes. Cada uno recibe su unidad, la profundidad, el catálogo del §4, los checks de `checks.md` y el formato de salida del §3. Lánzalos en paralelo y en segundo plano. Mientras trabajan, no hagas tú su mismo trabajo.

## 3. Trazado del estado del arte
Por cada funcionalidad del ámbito, reconstruye la cadena completa y el estado de cada eslabón:

`requisito → decisión del usuario o pregunta resuelta → ADR → documento del módulo (sección) → issue(s) → escenarios y tests requeridos → código y tests (si la profundidad lo incluye)`

Formato de salida de cada unidad, propia o de un analista:
- **Matriz de trazado**: una fila por funcionalidad, con las columnas de la cadena. Cada celda lleva la referencia (fichero y sección, o número), con «—» si falta, y su estado (vigente, sustituido, pendiente, implementado, sin test, etc.).
- **Contratos que expone y que consume**: eventos, endpoints, puertos, fachadas, tools, ajustes y códigos de error, con dónde se definen.
- **Supuestos y dependencias** de otras unidades: issues, spikes y decisiones.
- **Hallazgos preliminares** según el catálogo del §4.

Después, en la sesión principal, **cruza las unidades**:
- todo contrato consumido está definido y con la misma forma;
- toda dependencia apunta a algo que existe y en orden;
- las decisiones se aplican igual en todas partes.

## 4. Catálogo de incoherencias
Busca como mínimo:
1. **Contradicción** entre fuentes: dos sitios dicen cosas distintas de lo mismo.
2. **Decisión no propagada**: una pregunta resuelta, un ADR sustituido o una decisión de revisión que sigue apareciendo con su valor antiguo en otro sitio.
3. **Huecos de trazado**: requisito sin ADR o sin issue; issue sin sección de módulo; escenario sin test requerido; test requerido sin escenario.
4. **Contratos rotos**: evento, endpoint, puerto, código de error, ajuste o tool que se usa pero no se define, o que se define con otra forma.
5. **Dependencias y orden**: dependencias inexistentes, hacia delante o circulares; fases que no cierran; spikes pendientes que bloquean sin estar declarados.
6. **Estados desalineados**: el roadmap, el README, los índices y los issues no dicen lo mismo, incluida la numeración.
7. **Vocabulario**: términos fuera del glosario, sinónimos inventados y términos prohibidos.
8. **Seguridad y permisos**: la misma operación con reglas de autorización distintas según el documento.
9. **Cifras y límites**: el mismo número con valores distintos, o «propuesta local» presentada como decisión.
10. **Código frente a especificación** (solo si la profundidad lo incluye): desviaciones, issues «hechos» sin tests de sus escenarios, código sin issue, tests de arquitectura debilitados.
11. Los checks propios del proyecto, en [checks.md](checks.md).

## 5. Verificación adversaria
Antes de presentar nada, **verifica cada hallazgo** releyendo las fuentes citadas, sin fiarte del resumen de un analista. Descarta los falsos positivos y los que son cambios intencionados y documentados. Si hay muchos hallazgos o son delicados, puedes lanzar un verificador de solo lectura (Opus) con la lista.

Clasifica cada hallazgo que sobreviva:
- **Severidad**: **Bloqueante** (impide implementar o lleva a un error de datos o de seguridad), **Importante** (se implementaría mal o distinto según quién lea) o **Menor** (redacción, índices, vocabulario).
- **Necesita decisión del usuario**: sí o no. Es sí cuando hay que elegir entre fuentes o reabrir una decisión.
- **Corrección propuesta**.

## 6. Resultado
**Si es coherente** (sin bloqueantes ni importantes):
- Resumen del estado del arte: qué cubre el ámbito, la matriz de trazado condensada, los contratos clave, lo pendiente (spikes, preguntas abiertas, issues sin implementar) y los riesgos.
- Los menores, en una lista corta.

**Si no es coherente**:
1. Presenta los hallazgos agrupados por severidad, cada uno con su evidencia (fichero y sección de cada lado) y su corrección propuesta.
2. **Entrevista** al usuario con los que necesitan decisión: bloques de hasta 4 preguntas con `AskUserQuestion`. Cada pregunta se entiende por sí sola, nombra los ficheros y lleva primero la opción recomendada, marcada con «(Recomendado)». Si el usuario rechaza la herramienta o responde con matices, síguelo literalmente y vuelve a preguntar solo lo que falte.
3. Confirma la **tabla de decisiones** (hallazgo → decisión).
4. Propón el **plan de acción**: los cambios agrupados en PRs coherentes; qué fichero cambia y cómo; quién lo haría según el proyecto (ver `checks.md`: especificador, PM, a mano); el orden y las dependencias entre PRs; y qué preguntas abiertas nuevas habría que registrar. Cumple las reglas del proyecto: por ejemplo, un ADR aceptado no se edita, se sustituye.
5. **No ejecutes el plan.** Termina ahí. El usuario lo lanza cuando quiera.

**Antes de terminar**, pregunta si quiere guardar el resultado y dónde: un fichero en el repositorio (ruta propuesta en `checks.md`), un Artifact privado, o nada. Por defecto, nada: el resultado queda en la conversación.

## Reglas
- Solo lectura en todo el proceso. Ni tú ni los analistas editáis, hacéis commits ni abrís PRs. La única escritura posible es guardar el informe, y solo si el usuario lo pide al final.
- Cita siempre la evidencia (fichero y sección o línea) de cada afirmación del estado del arte y de cada hallazgo.
- No reabras decisiones por tu cuenta: si discrepas de una decisión tomada, preséntalo como hallazgo con «Decisión del usuario: sí».
- Mantén informado al usuario con mensajes cortos en cada fase (ámbito, reparto, trazado, verificación).
