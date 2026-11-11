# ADR-0036: Aprobaciones fuera de banda ejecutadas con el principal del dueño en su Sesión `Pwa`

- Estado: Aceptado
- Fecha: 2026-11-11
- Complementa a [ADR-0009](0009-servidor-mcp.md) y a [ADR-0024](0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0009](0009-servidor-mcp.md) prevé una confirmación humana en dos capas para las tools destructivas: MRTR (`input_required`) para los clientes que lo soporten y, si no, una **solicitud de aprobación** persistente aprobable desde la PWA. [ADR-0024](0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) añade que las tools sensibles (`manage_user`, `set_acl`, `issue_token`, `configure_replication`) solo se ejecutan tras una aprobación fuera de banda, y deja para E8 quién aprueba, la caducidad y **con qué principal se ejecuta la acción aprobada** ([Q26](../research/04-handoff-especificador.md#preguntas-abiertas)): el humano que aprueba, el cliente en nombre del usuario o un principal de sistema auditado.

El usuario lo decidió en la entrevista de E8 (2026-11-11). Además decidió que crear, editar o borrar Jobs desde una IA pase también por aprobación, coherente con [Q74](../research/04-handoff-especificador.md#preguntas-abiertas) (solo el propietario del Dispositivo gestiona sus Jobs, en sesión interactiva).

## Opciones consideradas
- **A. La acción aprobada se ejecuta con la identidad del humano que aprueba, en su Sesión `Pwa`.**
- **B.** Se ejecuta con el principal de la IA (Token o Sesión `OAuthClient`), al que la aprobación levanta el filtro de acciones sensibles una sola vez.
- **C.** Se ejecuta con un principal de sistema auditado.

## Decisión
**Opción A.**
- **Quién aprueba**: solo el **dueño** del Token o de la concesión OAuth que pidió la acción, en una **Sesión `Pwa`** (también la de la app Android, que es `Pwa`). El superadmin ve las solicitudes de todos (su lectura de las ajenas se audita), pero no aprueba en nombre de otro; tampoco las rechaza (provisional, [Q113](../research/04-handoff-especificador.md#preguntas-abiertas)). Nadie más las ve.
- **Con qué principal se ejecuta**: la del aprobador en su Sesión `Pwa`, con sus permisos de ese momento y los mismos casos de uso que la PWA. Si no tiene permiso, la acción falla y la solicitud queda `Failed`. Nadie gana permisos que no tenía: la IA no actúa, y el humano solo puede hacer lo que ya podía hacer desde la PWA. La auditoría de la acción registra al aprobador como principal y enlaza la solicitud (`approvalId`) y la credencial de la IA.
- **Límite por la credencial que pide**: al crear la solicitud y otra vez al aprobarla, cada Nodo objetivo tiene que estar en el alcance de la credencial de la IA y ser legible por ella (`read`, con su filtro de Token o concesión). Así una IA no puede pedir que el humano actúe sobre lo que ella no ve, aunque el humano sí pueda (por ejemplo, el superadmin en Espacios ajenos). Al aprobar se repite la preparación entera de la operación con el principal **actual** de la credencial (acción, alcance y, en `issue_token`, que no pida más de lo que la IA tiene), y tiene que salir bien.
- **Parámetros inmutables y ligados**: la solicitud guarda los parámetros canónicos (JSON canónico de RFC 8785) y su SHA-256, y una huella del estado de los objetivos al pedirla. Aprobar exige enviar el hash que vio el aprobador, el de la vista que se le mostró y la versión de la solicitud (`If-Match`). Si la huella de los objetivos cambió (movidos, renombrados, borrados) o la credencial que pidió ya no está vigente, la solicitud falla sin ejecutar; si solo cambió lo que se le mostró (por ejemplo, el número de ficheros de una carpeta), la aprobación se rechaza como `stale` y el humano tiene que revisarla de nuevo.
- **Texto de la IA aparte**: el servidor nunca intercala en sus frases texto libre que haya escrito la IA (nombres de Jobs o de Tokens, nombres visibles…); la PWA lo muestra en un campo aparte, rotulado «texto proporcionado por la IA».
- **Caducidad**: **1 hora**. Una solicitud caducada no se puede aprobar.
- **Una sola ejecución**: la transición `Pending → Executing` es atómica y condicional; una segunda aprobación, una aprobación tras la caducidad o tras el rechazo responden `409`.
- **Ejecución síncrona** en la petición de aprobación de la PWA, en una sola transacción o un único caso de uso, con un tiempo límite claramente menor que el plazo tras el que una ejecución se da por interrumpida. El resultado que ve la IA (con la tool `get_approval`) nunca incluye secretos: el secreto de un Token emitido o el enlace de una Invitación se muestran solo al aprobador, una vez.
- **Token de confirmación de MRTR** (capa 1 de ADR-0009): firmado, de un solo uso (nonce guardado), ligado a la tool, al hash de los parámetros y a la credencial, con caducidad corta. No vale para las operaciones que solo admiten aprobación, ni para las credenciales con la opción **«exigir aprobación fuera de banda»**, que fuerza la capa 2 en vez de MRTR para agentes desatendidos; está activada por defecto en los Tokens de IA y se elige en el consentimiento OAuth (decisión del usuario U3, 2026-11-11, revisión del PR #18).
- **Operaciones que solo admiten aprobación**: las sensibles de ADR-0024 (la tool `configure_replication` la añaden E10/E11 sobre el mismo mecanismo) y, por decisión del usuario, **crear, editar y borrar Jobs**. **Cancelar Ejecuciones**, también solo por aprobación, y que confirmar o rechazar borrados masivos **no** se exponga a la IA son la opción conservadora que eligió el agente (provisional, [Q109](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Avisos**: la PWA muestra una bandeja de aprobaciones con contador. El aviso por Web Push y webhooks es de E9, que consume los eventos de Approvals.

## Consecuencias
- Positivas:
  - Ninguna credencial de IA, ni robada ni manipulada por inyección de prompt, cambia permisos, usuarios, Tokens ni Jobs sin un humano que lo apruebe en una sesión interactiva, viendo lo que se ejecuta y el estado actual de sus objetivos. Lo destructivo pide confirmación en dos capas **solo** porque las credenciales de IA únicamente actúan por `/mcp`: hasta la revisión del PR #18 un Token de IA también valía en la API REST, donde `DELETE /api/nodes/{id}` no pide confirmación; con U1 (2026-11-11) la API REST lo rechaza ([ADR-0035](0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)). Un cliente OAuth con `dc.api` sí usa la API REST con su concesión, sin acciones sensibles y sin confirmación, como cualquier cliente de API: es una credencial de API, no una conexión MCP.
  - No hace falta un principal nuevo ni excepciones en Authorization: la ejecución usa los casos de uso y las reglas de la PWA.
  - La regla «solo el dueño aprueba» evita que un usuario con más permisos apruebe por error lo que pidió la IA de otro.
- Negativas:
  - La acción la firma el aprobador: en la auditoría, el principal es el humano, y hay que seguir `approvalId` para saber que la pidió una IA.
  - Si el dueño tiene más permisos en su Sesión `Pwa` que la IA (por ejemplo, un admin asignado o el superadmin), la acción aprobada usa esos permisos dentro de los objetivos que la IA puede ver; se acepta porque es el propio humano quien la ejecuta.
  - Una ejecución síncrona interrumpida (caída del proceso) deja la solicitud en `Interrupted` con el resultado desconocido; el aprobador lo comprueba en la PWA.
  - Gestionar Jobs desde una IA es más lento que desde la PWA.
  - MRTR depende de que el cliente muestre la pregunta a un humano; un agente desatendido la puede contestar solo. Por eso los Tokens de IA exigen aprobación fuera de banda por defecto (U3); quien la desactiva acepta ese riesgo.
  - Cualquier desmentido de S2 (por ejemplo, sobre MRTR) se registra en un ADR nuevo; este no se edita para cambiar su decisión.
- Implementación: [approvals.md](../modules/approvals.md), [mcp.md §5](../modules/mcp.md#5-confirmación-de-las-acciones-destructivas) e issues 0269–0274, 0283–0292 y 0300.
