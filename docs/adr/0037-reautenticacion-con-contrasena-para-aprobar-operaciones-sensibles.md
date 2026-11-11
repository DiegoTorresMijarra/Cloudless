# ADR-0037: Reautenticación con contraseña para aprobar operaciones sensibles

- Estado: Aceptado
- Fecha: 2026-11-11
- Complementa a [ADR-0036](0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) y a [ADR-0008](0008-identidad-puerto-openiddict.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0036](0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) decide que una solicitud de aprobación la aprueba solo su dueño en una Sesión `Pwa` y que la acción se ejecuta con su identidad. Al especificar E8 se aplicó de forma provisional que aprobar no pide la contraseña otra vez ([Q117](../research/04-handoff-especificador.md#preguntas-abiertas)): una Sesión `Pwa` robada ya puede hacer directamente lo que aprobaría.

El usuario lo resolvió el 2026-11-11: **aprobar las operaciones sensibles pide la contraseña otra vez**. Son las de [ADR-0024](0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md): `set_acl`, `issue_token`, `manage_user` y, cuando exista, `configure_replication`; en la revisión del PR #19 añadió crear y editar Jobs (D1). Las demás aprobaciones no la piden. Hace falta un flujo nuevo en Identity que respete el bloqueo por fallos de E1, y el segundo factor queda como evolución futura. Es un mecanismo de seguridad nuevo que cruza dos módulos (Identity y Approvals) y la PWA, por eso se registra en un ADR.

## Opciones consideradas
- **A. Prueba de reautenticación propia**: la PWA envía la contraseña a un endpoint de Identity, que la verifica con las reglas del inicio de sesión (Argon2id, bloqueo y límite de peticiones) y devuelve una **prueba** aleatoria, de un solo uso y de vida corta, ligada al usuario, a la Sesión `Pwa` y a la solicitud concreta. La aprobación la presenta y Approvals se la pide a Identity para consumirla.
- **B. *Step-up* de OIDC**: la PWA repite `/connect/authorize` con `prompt=login` (o `max_age`) y Approvals comprueba que el `auth_time` del access token es reciente.
- **C. Contraseña en la propia petición de aprobar**: Approvals recibe la contraseña y llama a Identity para verificarla.

## Decisión
**Opción A.** El usuario **confirmó este mecanismo** el 2026-11-11 en la revisión del PR #19 (D2): la prueba propia de Identity, tal como se describe aquí.
- **Qué la exige**: cada operación aprobable declara si exige reautenticación. La exigen `authorization.set_ace`, `authorization.remove_ace`, `identity.issue_token`, `identity.manage_user`, `replication.configure` (E10/E11) y, por **decisión del usuario del 2026-11-11** (revisión del PR #19, D1), también **`backup.create_job` y `backup.update_job`**: un Job decide qué carpetas de un equipo se copian y adónde, y la IA que lo pide puede leer el destino. Las demás (borrados, escrituras, movimientos, borrar Jobs, cancelar Ejecuciones) no. Un test de catálogo con la **lista cerrada** falla si una operación de la lista no la exige o si otra la exige sin estar en ella.
- **Obtener la prueba**: `POST /api/auth/reauthenticate` con la contraseña, el propósito (`approval`) y el id de la solicitud, solo con Sesión `Pwa` (también la de la app Android) autenticada con `Authorization: Bearer`; la cookie de autorización no lo autentica. Identity verifica la contraseña igual que el inicio de sesión: el mismo hash Argon2id, los mismos contadores de fallos y el mismo bloqueo de E1 (5 fallos, `LockoutDuration`, y por cuenta y dirección en el perfil Internet), y el mismo límite de peticiones por dirección. Un fallo cuenta para el bloqueo; con la cuenta bloqueada no se verifica nada.
- **La prueba**: `dc_rp_` seguido de 256 bits aleatorios, mostrada una sola vez; Identity guarda solo su SHA-256, el usuario, la Sesión, el propósito, el objetivo y la caducidad. Vale **5 minutos** (propuesta local) y **una sola vez**, y solo para esa Sesión y esa solicitud.
- **Consumo**: una única actualización condicional que exige a la vez el hash, el usuario, la Sesión, el propósito, el objetivo, que no esté consumida y que no haya caducado. Solo si no consume nada, una lectura posterior calcula el motivo del rechazo; por eso una prueba presentada para otra solicitud o desde otra Sesión no se gasta.
- **Aprobar**: si la operación exige reautenticación, `POST /api/approvals/{id}/approve` tiene que llevar la prueba. Approvals la consume a través de `Identity.Contracts`, justo antes de la transición `Pending → Executing`; sin prueba, o con una prueba caducada, usada, de otra Sesión o de otra solicitud, la aprobación se rechaza y la solicitud sigue `Pending`. Approvals nunca ve la contraseña.
- **Rechazar** nunca pide la contraseña (no ejecuta nada), tampoco al superadmin que rechaza una solicitud ajena ([Q113](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Auditoría**: Identity audita cada reautenticación correcta o fallida (y el bloqueo, como siempre); la entrada de la aprobación indica que hubo reautenticación.
- **Segundo factor**: queda como evolución futura. Cuando exista, el endpoint de Identity podrá pedirlo antes de emitir la prueba sin que Approvals ni la PWA cambien su contrato.

## Consecuencias
- Positivas:
  - Una Sesión `Pwa` robada (o una pestaña desatendida) ya no basta para aprobar cambios de permisos, Tokens nuevos, la gestión de usuarios ni Jobs nuevos o cambiados que pida una IA.
  - La contraseña solo la ve Identity, que ya tiene el bloqueo y el límite de peticiones; Approvals solo maneja una prueba opaca.
  - La prueba está ligada a una solicitud y vale una vez: no abre una ventana en la que cualquier petición pase por reautenticada, como haría un `auth_time` reciente (opción B).
  - El segundo factor se puede añadir en un solo sitio.
- Negativas:
  - Aprobar una operación sensible cuesta dos peticiones y teclear la contraseña. Si la aprobación falla después de consumir la prueba (la solicitud caducó, cambió la vista o se decidió en otro sitio), hay que volver a teclearla.
  - Los fallos al reautenticar cuentan para el bloqueo: quien tenga una Sesión `Pwa` robada puede bloquear la cuenta probando contraseñas. Es el mismo riesgo que ya acepta el cambio de contraseña de E1 (`invalid_current_password` cuenta para el bloqueo), y la recuperación es la de E1.
  - No protege lo que una Sesión `Pwa` robada puede hacer directamente sin aprobación (compartir, emitir Tokens desde la PWA…): eso queda fuera de esta decisión.
- Opciones descartadas:
  - **B**: obliga a la PWA (y al WebView aislado de la app Android, [ADR-0034](0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)) a salir de la pantalla de aprobación con una redirección completa, crea una autorización nueva en cada aprobación y deja un `auth_time` reciente que vale para cualquier petición durante la ventana, no para una aprobación concreta.
  - **C**: haría pasar la contraseña por Approvals y por sus logs de peticiones, y duplicaría en otro módulo la frontera del bloqueo.
- Implementación: [identity.md §15.10](../modules/identity.md#1510-reautenticación-para-aprobar-q117), [approvals.md §6.2](../modules/approvals.md#62-aprobar), [pwa.md §16.2](../modules/pwa.md#162-bandeja-de-aprobaciones) e issues 0303, 0304, 0306 y 0311.
