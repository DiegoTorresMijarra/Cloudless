# 05 — Preguntas resueltas

Preguntas de la [tabla del handoff](04-handoff-especificador.md#preguntas-abiertas) que ya están resueltas, trasladadas literalmente desde ella y ordenadas por número. Cada una tiene su ancla (`#qNN`): enlázalas y búscalas por id. Las preguntas nuevas se añaden al handoff y, al resolverse, se mueven aquí.

## Índice

Una línea por pregunta: `Qnn — inicio de la decisión — dónde impacta`.

- [Q1](#q1) — instalación directa (APK), sin Play. Acceso a todos los archivos disponible — ADR-0010
- [Q2](#q2) — grupos de usuarios en el MVP; la ACE individual sobrescribe a la de grupo — ADR-0007
- [Q3](#q3) — cuotas por espacio y por usuario (tamaño lógico; aviso al 80 %, bloqueo al 100 %) — Storage
- [Q4](#q4) — disparo configurable por disco; alcance (servidor, espacios o selección) y versiones… — ADR-0019
- [Q5](#q5) — solo miniaturas de imágenes en el MVP (validar soporte HEIC) — Storage, PWA
- [Q6](#q6) — Web Push + notificaciones locales Android + webhooks (ntfy, Telegram); sin correo. Nota… — ADR-0020, ADR-0038
- [Q7](#q7) — por defecto 10 versiones o 90 días (lo que se cumpla antes) y papelera de 30 días… — Storage
- [Q8](#q8) — `DeviceCloud.<Modulo>.Contracts` contiene los DTOs de entrada y salida de los casos de… — ADR-0002, docs/modules/
- [Q9](#q9) — son distintos. En `Shared/DeviceCloud.Contracts` van solo los DTOs que consumen los… — ADR-0002, ADR-0011
- [Q10](#q10) — ADR-0022 (`Aceptado`, complementa a ADR-0002 sin editarlo): once módulos, con… — ADR-0002, ADR-0020, ADR-0022
- [Q11](#q11) — los adaptadores fuera del MVP (`Replication.GoogleDrive`, `Replication.OneDrive`… — ADR-0015, ADR-0016
- [Q12](#q12) — se confirma el compose único con perfiles `seaweedfs`/`rustfs` y el alias de red común… — ADR-0005, ADR-0018, E0 (0012)
- [Q13](#q13) — sí, los tests de arquitectura prohíben también paquetes NuGet concretos por capa (p. ej… — ADR-0002, ADR-0017, E0 (0099)
- [Q14](#q14) — `.devicecloud-target.json` va dentro de `DeviceCloud-Export/` (ADR-0019). Corregida la… — ADR-0019, E10
- [Q15](#q15) — política de contraseñas según NIST SP 800-63B: mínimo 12 caracteres, máximo de al menos… — E1 (0016, 0018), ADR-0018
- [Q16](#q16) — registro manual de clientes OAuth solo por el `superadmin` (no por los `admin`), sin DCR… — ADR-0008, ADR-0009, E1 (0032, 0038), E8
- [Q17](#q17) — Identity lee sus ajustes con `IIdentitySettings` desde la configuración (variables de… — Settings, E1 (0019), E5
- [Q18](#q18) — la credencial y el estado del Dispositivo (identidad, vinculación, revocación… — Identity, Backup, Storage
- [Q19](#q19) — con `AdminAssignment(admin, Espacio | usuario)`, que solo gestiona el `superadmin`, un… — ADR-0007, E1 (0016, 0026), E3 (0079, 0080, 0081)
- [Q20](#q20) — puede haber varios `superadmin`; solo un superadmin promueve a otro; siempre debe quedar… — ADR-0007, E1 (0026, 0033)
- [Q21](#q21) — dependencia aprobada `Konscious.Security.Cryptography.Argon2` con m = 64 MiB, t = 3, p =… — ADR-0003, E1 (0018)
- [Q22](#q22) — dependencia aprobada `angular-auth-oidc-client`. Aplicado en el issue 0035 — ADR-0003, E1 (0035)
- [Q23](#q23) — el asistente de primer arranque exige un código de instalación de un solo uso que se… — ADR-0018, E1 (0021, 0035)
- [Q24](#q24) — al emitir un Token, cada `scopeNodeId` debe existir y estar activo (`400 invalid_scope`)… — ADR-0007, E1 (0030), E3 (0088)
- [Q25](#q25) — el formato de los scopes de Nodos y acciones para clientes MCP (scopes por acción con… — ADR-0008, ADR-0009, ADR-0024, E8
- [Q26](#q26) — una IA conectada por OAuth tiene el mismo límite que los Tokens de IA (opción (c), sin… — ADR-0009, E1 (0022, 0030, 0032, 0038, 0039), E2 (0049), E8
- [Q27](#q27) — mecanismo común de eventos en proceso sin outbox (ver Q36) — ADR-0002, E1, E2
- [Q28](#q28) — las claves de OpenIddict y el anillo de Data Protection se guardan en PostgreSQL; se… — ADR-0003, ADR-0008, ADR-0014, ADR-0019, E1 (0022), E10
- [Q29](#q29) — E10 define el puerto `IReplicationTarget`, `ReplicationBinding` y `ReplicaState` mínimos… — ADR-0015, ADR-0019, E10, E11
- [Q30](#q30) — desde E1 el Host sirve la salida de `ng build` en el mismo origen que la API; el… — ADR-0003, ADR-0018, E0 (0014), E1 (0035)
- [Q31](#q31) — Token, Sesión, Familia de refresh tokens, Invitación, Código de vinculación y Cliente… — Glosario
- [Q32](#q32) — (1) se aprueba el comando de recuperación fuera de banda en el contenedor (`identity… — E1 (0016, 0023, 0027, 0040, 0073), ADR-0018
- [Q33](#q33) — `RefreshReuseLeeway` = 0 s por defecto; la PWA coordina el refresco entre pestañas con… — E1 (0019, 0024, 0029, 0034, 0035), S3
- [Q34](#q34) — revincular un Dispositivo en `relink_required` reutiliza el mismo `Device`: se emite una… — E1 (0028, 0029, 0037, 0039), E2 (0054), E4, E6, E7
- [Q35](#q35) — `ForwardedHeaders` desactivado por defecto; con el perfil `proxy`, activado solo para los… — ADR-0018, E0 (0012), E1 (0019, 0023, 0039, 0073)
- [Q36](#q36) — cada módulo define en su `Contracts` sus eventos y su interfaz de manejador… — ADR-0002, E1, E2 (0048, 0051, 0054, 0067), E4
- [Q37](#q37) — el puerto `IAuthorizationService` en `Authorization.Contracts` es el definitivo, con una… — ADR-0007, E2 (0049 y siguientes), E3
- [Q38](#q38) — lo decidido es que mover entre Espacios se permitirá y se especifica en E5. Propuesta de… — E2 (0041, 0053), E3 (0076), E5
- [Q39](#q39) — registrada en ADR-0021 (`Propuesto`; pasa a `Aceptado` en el PR #8 con Q40; complementa a… — ADR-0004, ADR-0021, Glosario ("Política de retención"), E2 (storage.md §2.5)
- [Q40](#q40) — los 90 días de retención se cuentan desde `SupersededAt`. ADR-0004 y ADR-0021 pasan a… — ADR-0004, ADR-0021, E2 (0042, 0060)
- [Q41](#q41) — SkiaSharp (MIT) para JPEG, PNG y WebP (dependencia aprobada); Magick.NET para HEIC solo… — ADR-0003, E2 (0065, 0066)
- [Q42](#q42) — sin borrado definitivo de usuarios en el MVP. Los usuarios solo se desactivan; su fila se… — E1 (dominio de Identity), E2 (0068, 0069)
- [Q43](#q43) — E2 audita cada Versión (`storage.version.created`, una entrada por alta, también en los… — E2 (0055, 0071), E3 (0089, 0098), E4
- [Q44](#q44) — al vincular un Dispositivo, su `DeviceRoot` se crea en la raíz del Espacio personal del… — E2 (0053, 0054), E4
- [Q45](#q45) — E2 define el punto de extensión `IBlobHoldProvider` en `Storage.Contracts` sin… — ADR-0004, ADR-0015, ADR-0019, E2 (0063), E10, E11
- [Q46](#q46) — se mantiene la propuesta P1/P2 del issue 0001 (`OpenReadAsync` → `BlobNotFoundException`… — ADR-0005, S1 (0001, 0002), E2
- [Q47](#q47) — el Espacio personal nace sin cuota propia (`QuotaBytes = null`) y lo limita la cuota del… — E2 (0051, 0056)
- [Q48](#q48) — la propuesta del issue 0068 tal cual (con E3, «admin sobre Espacios de usuarios `user`»… — ADR-0007, E2 (0068), E8
- [Q49](#q49) — una Sesión `Device` no ejerce `share`, `admin` ni `token.issue`, tampoco en su… — ADR-0007, E1, E2 (0049), E3 (0078), E4
- [Q50](#q50) — ADR-0023 (`Aceptado`, complementa a ADR-0007 sin editarlo) registra que el propietario… — ADR-0007, ADR-0023, E3 (0075, 0077)
- [Q51](#q51) — el principal de una ACE es solo usuario o grupo. Corregida la arquitectura §3 y la… — ADR-0007, E3 (0074, 0076)
- [Q52](#q52) — asignación automática (`Origin = CreatedByAdmin`, auditada) al crear un usuario `user` o… — ADR-0007, E1 (0025), E2 (0048: `UserCreated.CreatedBy`; 0050), E3 (0080, 0081: `SpaceCreated.CreatedByUserId`)
- [Q53](#q53) — asignar un usuario a un admin le da acceso a los Espacios de ese usuario: cuentan como… — ADR-0007, ADR-0023, E2 (0068, 0069), E3 (0075, 0077, 0079, 0081, 0082, 0090)
- [Q54](#q54) — se acepta y se documenta: mover exige `move` sobre el Nodo y `write` sobre el destino… — ADR-0007, E2 (0053), E3
- [Q55](#q55) — E3 no cambia los listados de Storage; E5 decide si filtra los hijos por `read` y recorta… — E2 (0052), E3 (0087, 0094), E5
- [Q56](#q56) — caché solo por petición; una caché global solo si la medición de 0094 no cumple los… — ADR-0007, E3 (0094)
- [Q57](#q57) — propuesta por defecto de 0090, ampliada con Q53: un admin ve las entradas de sus Espacios… — ADR-0007, E3 (0089, 0090)
- [Q58](#q58) — sin ACE automática para el propietario anterior; un admin no puede nombrarse propietario… — ADR-0007, ADR-0023, E2 (0050, 0069), E3 (0081, 0082)
- [Q59](#q59) — `GET /api/directory/principals` para cualquier sesión interactiva (propuesta de 0087) — E3 (0087), E5
- [Q60](#q60) — única excepción a `ace_affects_self`: el propietario puede poner o quitar ACEs de grupos… — ADR-0007, ADR-0023, E3 (0084)
- [Q61](#q61) — se acepta y se documenta que el admin gestione la pertenencia a sus grupos sin el `share`… — ADR-0007, ADR-0023, E3 (0083, 0095)
- [Q62](#q62) — se acepta (instancia familiar, todo auditado). La PWA (E5) avisará al usuario de que su… — ADR-0007, E1 (0025, 0027), E3 (0079, 0080, 0081, 0082, 0084, 0090), E5
- [Q63](#q63) — restablecer la herencia exige el `share` limitado sobre `Allow ∪ Deny` de las ACEs que se… — ADR-0007, ADR-0023, E3 (0085)
- [Q64](#q64) — `CredentialId` se fija de forma condicional (`WHERE CredentialId IS NULL AND RevokedAt IS… — E1 (0029, 0034), Q33, Q34
- [Q65](#q65) — se documenta que un código de revinculación da acceso al `DeviceRoot` completo y que la… — E1 (0028, 0029, 0037, 0039), Q34
- [Q66](#q66) — la lista local de contraseñas comunes son las 100 000 más comunes de SecLists (licencia… — ADR-0003, E1 (0018)
- [Q67](#q67) — no (2026-11-04, PR #8): eliminar (0068) o reasignar (0069/0081) el Espacio personal de un… — ADR-0023, E2 (0068, 0069), E3 (0079, 0081)
- [Q68](#q68) — nadie se quita a sí mismo de un grupo (`403 cannot_remove_self`), superadmin incluido… — ADR-0007, ADR-0023, E3 (0083)
- [Q69](#q69) — el propietario puede forzar `RelinkRequired` desde la PWA («este equipo no llegó a… — E1 (0029, 0034, 0037, 0135), Q34, Q64
- [Q70](#q70) — sí, el control total del superadmin (base `Superadmin`) solo vale en Sesiones `Pwa`; sus… — ADR-0007, ADR-0023, ADR-0025, E3 (0075, 0077, 0078, 0092), E4 (0109), E8
- [Q71](#q71) — `link` solo si el usuario del Dispositivo ya tiene alguna Versión con ese Blob; si no… — ADR-0004, ADR-0013, ADR-0026, E2, E4 (0103, 0112)
- [Q72](#q72) — al crear un Job se reutiliza el `DeviceRoot` que el Dispositivo ya tenga en el Espacio… — E4 (0109), E5, storage.md §6.3, Q44
- [Q73](#q73) — crear un Job o cambiar su destino exige `backup.manage` y `write` sobre el destino (`403… — ADR-0007, E4 (0109)
- [Q74](#q74) — solo el propietario del Dispositivo gestiona sus Jobs (crear, editar, borrar, activar o… — ADR-0007, ADR-0023, E4 (0109, 0121, 0127), E5
- [Q75](#q75) — hay borrado masivo si en una Ejecución se borran más de 100 ficheros, o más del 20 % de… — E4 (0104, 0121), E5
- [Q76](#q76) — las 60 peticiones por minuto y Dispositivo cubren `/api/backup/*`; tus y `/api/uploads/*`… — ADR-0018, E4 (0126, 0132), S3
- [Q77](#q77) — como mucho 8 subidas abiertas y 20 GiB de staging por Dispositivo, además del espacio… — E4 (0115, 0132), S3
- [Q78](#q78) — se confirma la regla aplicada. Limpia el atraso de un Job una Ejecución `Completed`, o… — E4 (0119, 0125), E9
- [Q79](#q79) — los metadatos tus de ADR-0012 son obligatorios en la creación (`400… — ADR-0012, E4 (0115), E6, E7
- [Q80](#q80) — la reserva es una garantía; las partes ya reservadas se respetan aunque un admin baje la… — E2 (storage.md §2.7), E4 (0101, 0129)
- [Q81](#q81) — se reescribe la arquitectura §5.5b para que describa el plan completo con reserva: al… — Arquitectura §5.5b, E4 (0113)
- [Q82](#q82) — solo cuenta como actividad el progreso real (lotes, cierre, `replan`, `complete`, `PATCH`… — E4 (0111, 0123, 0127), E5, storage.md §2.7
- [Q83](#q83) — los borrados masivos pendientes (`GET /api/backup/jobs/{id}/pending-deletions` y `GET… — E4 (0121, 0127), E5
- [Q84](#q84) — la consulta de «Ejecuciones activas con reserva por Espacio y por usuario» (solo… — E4 (0127), E5, storage.md §2.7
- [Q85](#q85) — se aprueba `tus-js-client` (MIT, el cliente de referencia) detrás de la interfaz… — E5 (0158), pwa.md §5.3, ADR-0030
- [Q86](#q86) — se confirma la regla del mismo propietario actual: con base `AdminAssignment` en el… — E5 (0143, 0155), storage.md §12.1, ADR-0023
- [Q87](#q87) — para mover entre Espacios se exige `move` + `delete` sobre el origen y `write` sobre el… — E5 (0143, 0155, 0162, 0173), storage.md §12.1, authorization.md §14.2
- [Q88](#q88) — se aceptan los tickets de descarga y deben ser cortos: los `attachment` (descargas y ZIP)… — E5 (0141, 0142, 0157), storage.md §12.4
- [Q89](#q89) — una subida interactiva con «nueva Versión» pasa siempre a ser la Versión actual, aunque… — E5 (0145, 0147, 0159), storage.md §12.6
- [Q90](#q90) — se confirma el `404` sin `read` para todo identificador de Nodo de una petición, sin… — E2 (0052, 0057, 0061, 0066), E3 (0084, 0085, 0086), E5 (0139, 0175), storage.md §12.2
- [Q91](#q91) — se confirma que el catálogo editable son solo las categorías de los ejemplos del usuario… — E5 (0138, 0167), ADR-0029
- [Q92](#q92) — se confirma el puerto aparte `IBlobStoreCapacityProbe`: con FileSystem, el disco real… — E5 (0150, 0168), S1, storage.md §12.7
- [Q93](#q93) — se confirma que en las subidas interactivas el hash del cliente es opcional y el servidor… — E5 (0146, 0147, 0158), ADR-0012, ADR-0028
- [Q94](#q94) — se aprueban, además de `Microsoft.Data.Sqlite`… — E6 (0186, 0192, 0195, 0196, 0203, 0207, 0209, 0219), agente-pc.md §2
- [Q95](#q95) — se confirma el cliente tus propio sobre `HttpClient` en `DeviceCloud.Client`, que sigue… — E6 (0190), cliente-dotnet.md §5
- [Q96](#q96) — se confirma la tarea programada y, si Windows la deniega, la clave `HKCU\…\Run`; nunca se… — E6 (0195, 0207, 0213), ADR-0031
- [Q97](#q97) — se confirma que el catálogo y los paquetes solo se descargan con Sesión `Pwa` o `Device`… — E6 (0181, 0208, 0210), backup.md §15.3
- [Q98](#q98) — los `.deb`, `tar.gz` y MSI se firman con minisign. La clave privada la custodia el… — E6 (0209), ADR-0031
- [Q99](#q99) — se confirma que los paquetes van dentro de la imagen del servidor de la misma versión… — E6 (0181, 0209), backup.md §15.3
- [Q100](#q100) — el servidor rechaza las rutas UNC de Windows al crear o editar un Job con `400… — E6 (0194, 0197), E5 (0148, 0169)
- [Q101](#q101) — se confirma que `unlink` deja el Dispositivo en `relink_required`, `--revoke` lo revoca y… — E6 (0182, 0220), identity.md §13
- [Q102](#q102) — se confirma que lo restaurado conserva la `SourceMTime` de la Versión, con la precisión… — E6 (0204), agente-pc.md §9
- [Q103](#q103) — `restore --include-trash` lista y descarga en solo lectura lo que está en la papelera… — E6 (0183, 0184), ADR-0032
- [Q104](#q104) — se confirma que no hay selector de carpetas del Dispositivo en E6; E7 puede añadir el… — E6, E5 (0169), E7
- [Q105](#q105) — se acepta la lista mínima tal como estaba aplicada: Capacitor 8, WorkManager, OkHttp… — E7 (0224, 0225, 0226, 0231, 0232, 0245, 0254), ADR-0010
- [Q106](#q106) — se acepta que la PWA vaya empaquetada en el APK y servida desde `https://localhost`, sin… — E7 (0222, 0223, 0244, 0245), ADR-0010, ADR-0033, ADR-0034, Q30
- [Q107](#q107) — la app confía en las CA del sistema y en las instaladas por el usuario en Android, sin… — E7 (0226, 0244), ADR-0018, ADR-0033
- [Q108](#q108) — se aprueba `MetadataExtractor` (Apache-2.0) solo en `Storage.Infrastructure`, detrás de… — E8 (0278, 0279), E0 (0099), storage.md §14.2
- [Q109](#q109) — se confirma la propuesta aplicada: cancelar una Ejecución, solo con aprobación del dueño… — E8 (0280, 0290), backup.md §17, ADR-0036
- [Q110](#q110) — se confirma que `move_node` solo mueve dentro del mismo Espacio; con destino en otro… — E8 (0281, 0302), mcp.md §4.2
- [Q111](#q111) — se confirma que `manage_user` solo admite `create` (rol `user`), `deactivate`… — E8 (0289), mcp.md §4.5
- [Q112](#q112) — simetría. Un Token de IA (`dc_ai_…`) solo vale en `/mcp` y la API REST lo rechaza con… — E8 (0265), mcp.md §3.1
- [Q113](#q113) — el superadmin puede rechazar solicitudes ajenas como freno de emergencia, solo en su… — E8 (0272, 0292, 0305, 0306), approvals.md §5, ADR-0036
- [Q114](#q114) — Tasks para las aprobaciones. Si el cliente soporta la extensión Tasks… — E8 (0286, 0307), S2 (0003, 0004), E10, E11, mcp.md §1
- [Q115](#q115) — sí, la propuesta aplicada. Toda conexión OAuth de terceros elige su alcance (Nodos y… — E1 (0032, 0038), E8 (0259, 0260), ADR-0035
- [Q116](#q116) — `read_text` con `offset` y `length` (en bytes) para leer por tramos de hasta 1 MiB… — E8 (0277), mcp.md §6.1
- [Q117](#q117) — reautenticación para aprobar operaciones sensibles: `set_acl`, `issue_token`… — E8 (0272, 0290, 0292, 0303, 0304, 0306, 0311), approvals.md §12, ADR-0037
- [Q118](#q118) — clientes OAuth confidenciales. El superadmin puede registrarlos; el servidor genera el… — E1 (0032, 0038), E8 (0299, 0308, 0309, 0310), S2 (0003), mcp.md §3.5
- [Q119](#q119) — se aprueba `Lib.Net.Http.WebPush` (MIT) para el cifrado `aes128gcm` y la firma VAPID… — E9 (0333), notifications.md §8.4
- [Q120](#q120) — se acepta la propuesta aplicada. El *feed* del canal Android usa la Sesión `Device`… — E9 (0334, 0340, 0341), notifications.md §9, ADR-0033
- [Q121](#q121) — solo `https`, también para los destinos de la lista permitida, tal como estaba aplicada… — E9 (0314, 0315), notifications.md §8.6, ADR-0038
- [Q122](#q122) — lista cerrada de servicios push en configuración (FCM, Mozilla, Windows y Apple), en 443… — E9 (0332), notifications.md §8.4
- [Q123](#q123) — el admin gestor no recibe avisos de sus usuarios ni Espacios asignados; los ve en la PWA… — E9 (0316), notifications.md §2.2
- [Q124](#q124) — la suscripción queda ligada a la Sesión `Pwa`, tal como estaba aplicada (se borra al… — E9 (0332, 0337), notifications.md §8.4
- [Q125](#q125) — sin plantilla de Gotify en el MVP, tal como estaba aplicada. Planteamiento original… — E9 (0330), notifications.md §8.5
- [Q126](#q126) — «Ocultar nombres» viene activado por defecto en los webhooks hacia destinos públicos (por… — E9 (0316, 0329, 0338), notifications.md §7.2
- [Q127](#q127) — se excluyen del volcado los hashes de contraseña (`UserCredential`, todos los `Kind`)… — E10 (0359, 0372, 0373), ADR-0042, identity.md §17
- [Q128](#q128) — se aplican las reglas de E8. Un Destino del servidor de alcance parcial se ve y se lanza… — E10 (0384, 0385), mcp.md §14.1, replication.md §11
- [Q129](#q129) — se aprueba `QRCoder` (MIT, salida SVG), tal como estaba aplicada; la licencia y la… — E11 (0405, 0438), replication-s3.md §6
- [Q130](#q130) — solo `https`, también para las entradas de la lista permitida de la réplica, tal como… — E11 (0402, 0412), replication-s3.md §17
- [Q131](#q131) — era una discrepancia entre el glosario y la decisión 6 del usuario en E11, que ya decía… — E11 (0412, 0414), replication-s3.md §1, glosario
- [Q132](#q132) — restaura desde la réplica quien tenga `restore` + `read` efectivos sobre el Nodo, con las… — E11 (0428, 0429, 0440), replication-s3.md §16, ADR-0045
- [Q133](#q133) — el anillo de Data Protection se cifra en reposo con `ProtectKeysWithCertificate`… — E1 (0022, 0448), E9, E11 (0405, 0443, 0449, 0450), ADR-0046, ADR-0043, replication-s3.md §8
- [Q135](#q135) — pasan a `Aceptado` ADR-0002, 0003, 0006, 0007, 0008, 0012, 0013, 0017 y 0018 (solo su… — PR 1: ADR-0002, 0003, 0006, 0007, 0008, 0012, 0013, 0017, 0018 y ADR-0047, `docs/README.md`, ingest.md §12.1, cliente-dotnet.md e issues 0115, 0190 y 0231
- [Q136](#q136) — regla única para el error de Sesión. `session_kind_not_allowed` siempre que una Sesión… — PR 2: authorization.md §15, los códigos de error de todos los módulos (approvals.md §6, replication.md, backup.md, identity.md, storage.md, notifications.md, mcp.md) y sus escenarios, incluido 0217
- [Q137](#q137) — se mantienen los patrones estrictos del test del catálogo de secretos del volcado; cada… — PR 1: ADR-0048. PR 2: issue 0359 (aportaciones de cada módulo), replication.md §3.3 y §7.2, identity.md §17.1 y los documentos de Storage, Authorization, Backup, Ingest, Approvals, Notifications y Settings
- [Q138](#q138) — el tope de 90 días de Object Lock `COMPLIANCE` se aplica a la retención total: con… — PR 1: ADR-0049. PR 4: replication-s3.md §11 y su tabla de validación, issues 0399 y 0413
- [Q139](#q139) — tras `restore-from-export --new-instance-id`, `AdoptDisk` también admite un marcador con… — PR 1: ADR-0049. PR 4 (decisión del usuario): replication.md §5.2 y §6 e issues 0398, 0361 y 0375
- [Q140](#q140) — «bucket» se sustituye por «Contenedor del motor», que entra en el glosario como el… — PR 1: glosario, storage.md, issue 0047, 03-arquitectura, `docs/prompts/sesion-setup.md`, `.claude/skills/coherence/checks.md` y `.claude/agents/impl-*.md`
- [Q141](#q141) — los 14 y 30 días de E11, el 1 % con mínimo 100 de E10 y los objetivos p95 de Q56 son… — PR 3: replication.md, storage.md, authorization.md, roadmap, `docs/README.md`, los prompts `implementacion-local-e3.md` y `implementacion-local-e5.md` y los issues de E3, E5, E10 y E11 que citan esas cifras (entre ellos 0094 y 0176)
- [Q142](#q142) — un export que termina `Interrupted` sí se avisa con `export.run_failed`, como ya decía… — PR 2: replication.md §12.4 e issue 0387
- [Q143](#q143) — el listado por ACL se optimiza en un issue aparte (0451), sin caché global, y la búsqueda exige que el índice trigram sea utilizable, no que PostgreSQL lo elija — E3 (0451), E5 (0176)
- [Q147](#q147) — app Android: ubicación de las fotos, Wi-Fi sin internet, carpeta SAF vacía, `base-uri` y dos dependencias — ADR-0010, E7
- [Q148](#q148) — app Android: recorrido completo solo en API 36, desvincular en local sin Sesión y cancelar la confirmación al revincular — E7
- [Q149](#q149) — app Android: dos criterios de 0256 aceptados con diferencias (`iframe` del mismo origen y `adb backup` del APK de depuración)
- [Q152](#q152) — una credencial con alcance solo ve sus Espacios en `GET /api/me/storage` — E2, E8

## Preguntas

### Q1

**Resuelta**: instalación directa (APK), sin Play. Acceso a todos los archivos disponible

**Dónde impacta**: ADR-0010

### Q2

**Resuelta**: grupos de usuarios en el MVP; la ACE individual sobrescribe a la de grupo

**Dónde impacta**: ADR-0007

### Q3

**Resuelta**: cuotas por espacio y por usuario (tamaño lógico; aviso al 80 %, bloqueo al 100 %)

**Dónde impacta**: Storage

### Q4

**Resuelta**: disparo configurable por disco; alcance (servidor, espacios o selección) y versiones configurables en cada export

**Dónde impacta**: ADR-0019

### Q5

**Resuelta**: solo miniaturas de imágenes en el MVP (validar soporte HEIC)

**Dónde impacta**: Storage, PWA

### Q6

**Resuelta**: Web Push + notificaciones locales Android + webhooks (ntfy, Telegram); sin correo. **Nota (2026-11-24)**: Telegram quedó fuera en E9 por [ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), que precisa ADR-0020 y lo sustituye solo en Telegram y UnifiedPush

**Dónde impacta**: ADR-0020, ADR-0038

### Q7

**Resuelta**: por defecto 10 versiones o 90 días (lo que se cumpla antes) y papelera de 30 días; editable por espacio. **Matizada en E2** por [ADR-0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md) (Q39): política por Espacio con override por carpeta y Versión actual protegida

**Dónde impacta**: Storage

### Q8

**Resuelta** (2026-11-04, PR #8): `DeviceCloud.<Modulo>.Contracts` contiene los DTOs de entrada y salida de los casos de uso, las interfaces de fachada pública del módulo (las únicas que otro módulo puede inyectar) y los eventos que publica; sin entidades, sin puertos de salida y sin referencias a otras capas del mismo módulo. Aplicado en la [arquitectura §2](03-arquitectura-propuesta.md#2-módulos-monolito-modular), identity.md §3.3–§3.4, storage.md §3.3 y §11, authorization.md §3.2–§3.3 y el issue 0020

**Dónde impacta**: ADR-0002, docs/modules/

### Q9

**Resuelta** (2026-11-04, PR #8): son distintos. En `Shared/DeviceCloud.Contracts` van **solo** los DTOs que consumen los clientes .NET, es decir, el protocolo de backup (manifiestos, Ejecuciones, Jobs para el agente y tus), sin referencias a código de servidor; el resto de DTOs REST (los que solo usa la PWA) siguen en `DeviceCloud.Api`, como en E1 y E2 (precisión del usuario en la revisión del PR #8). El adaptador de entrada mapea entre los DTOs del protocolo y los de `DeviceCloud.<Modulo>.Contracts`. Aplicado en la arquitectura §2, [storage.md §11](../modules/storage.md#11-dependencias-abiertas) y `docs/prompts/implementacion-local-e3.md`. La regla de proyectos ya existe en los tests de arquitectura de la Fase 0; el issue 0099 la extiende a paquetes

**Dónde impacta**: ADR-0002, ADR-0011

### Q10

**Resuelta** (2026-11-04, PR #8): [ADR-0022](../adr/0022-once-modulos-con-notifications-y-settings.md) (`Aceptado`, complementa a ADR-0002 sin editarlo): once módulos, con Notifications y Settings (`DeviceCloud.Settings.*`). Aplicado en la arquitectura §2 y en la tabla de ADRs de `docs/README.md`

**Dónde impacta**: ADR-0002, ADR-0020, ADR-0022

### Q11

**Resuelta** (2026-11-04, PR #8): los adaptadores fuera del MVP (`Replication.GoogleDrive`, `Replication.OneDrive`, `Import.AppleExport`) se crean con su épica. Anotado en la arquitectura §2

**Dónde impacta**: ADR-0015, ADR-0016

### Q12

**Resuelta** (2026-11-04, PR #8): se confirma el compose único con perfiles `seaweedfs`/`rustfs` y el alias de red común `blobstore`, y se añade un perfil `proxy` con **Caddy** para el modo Internet (ADR-0018). Aplicado en el issue [0012](../../issues/00-fundaciones/0012-incorporar-el-servidor-al-compose-con-dockerfile-completo.md) (perfil `proxy` y `ForwardedHeaders`, ver Q35) y en la arquitectura §1–§2

**Dónde impacta**: ADR-0005, ADR-0018, E0 (0012)

### Q13

**Resuelta** (2026-11-04, PR #8): sí, los tests de arquitectura prohíben también paquetes NuGet concretos por capa (p. ej. EF Core o ASP.NET Core en `Domain`/`Application`) a nivel de csproj. Issue nuevo [0099](../../issues/00-fundaciones/0099-prohibir-paquetes-nuget-por-capa-en-los-tests-de-arquitectura.md) (E0); 0017 lo referencia

**Dónde impacta**: ADR-0002, ADR-0017, E0 (0099)

### Q14

**Resuelta** (2026-11-04, PR #8): `.devicecloud-target.json` va dentro de `DeviceCloud-Export/` (ADR-0019). Corregida la [arquitectura §5.6](03-arquitectura-propuesta.md#56-export-a-disco-externo-recuperación-ante-fallo-del-servidor)

**Dónde impacta**: ADR-0019, E10

### Q15

**Resuelta** (2026-11-04, PR #8): política de contraseñas según NIST SP 800-63B: mínimo **12** caracteres, máximo de al menos **64** (se fija en 128, decisión local), **sin reglas de composición**, espacios y Unicode permitidos (normalizado NFKC), comprobación contra una **lista local** de contraseñas comunes incluida en la imagen (sin llamadas externas) y contra el nombre de usuario. El bloqueo por cuenta y por dirección (Q32) no cambia. Aplicado en identity.md §2.3, §3.1, §4, §9 y §11, los issues 0016, 0018, 0021, 0023, 0039 y 0073, y una nota en [00-contexto-y-requisitos.md](00-contexto-y-requisitos.md#usuarios-y-permisos). El origen de la lista lo fija Q66 (resuelta: SecLists)

**Dónde impacta**: E1 (0016, 0018), ADR-0018

### Q16

**Resuelta** (2026-11-04, PR #8): registro manual de clientes OAuth **solo por el `superadmin`** (no por los `admin`), sin DCR; el issue 0032 **se revisa con la conclusión del spike S2 antes de implementarse**. Aplicado en identity.md §5 y §6.8 y en el issue 0032

**Dónde impacta**: ADR-0008, ADR-0009, E1 (0032, 0038), E8

### Q17

**Resuelta** (2026-11-04, PR #8): Identity lee sus ajustes con `IIdentitySettings` desde la configuración (variables de entorno); la edición desde la PWA se especifica con la administración de E5. Aplicado en identity.md §1 y §4, storage.md y authorization.md §1 y el issue 0019. **Aplicado en E5** (2026-11-07, PR #12): los **ajustes de negocio** se guardan en la base de datos y los edita desde la PWA solo el superadmin en Sesión `Pwa`; la variable de entorno solo siembra el valor inicial (una vez editado manda la base de datos; la PWA muestra el origen y el Host avisa en el log si difieren); la infraestructura sigue solo en entorno; validación por ajuste y auditoría con el valor anterior y el nuevo. Registrado en [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md) (complementa a ADR-0022) y en [settings.md](../modules/settings.md); issues 0136–0138 y 0167. El catálogo exacto queda en Q91

**Dónde impacta**: Settings, E1 (0019), E5

### Q18

**Resuelta** (2026-11-04, PR #4): la **credencial** y el **estado** del Dispositivo (identidad, vinculación, revocación, `relink_required`) viven en Identity. Lo **operativo** (Jobs, Ejecuciones, `DeviceRoot`, última conexión) vive en Backup (E4), referenciando el `DeviceId`; el `DeviceRoot` es un Nodo de Storage. Se comunican por `Contracts` (eventos `DeviceLinked`/`DeviceRevoked` y consultas de `IIdentityQueries`). Reflejado en identity.md §1 y storage.md §1

**Dónde impacta**: Identity, Backup, Storage

### Q19

**Resuelta** (E3, PR #5): con `AdminAssignment(admin, Espacio | usuario)`, que solo gestiona el `superadmin`, un `admin` gestiona únicamente los usuarios y Espacios que tiene asignados (`IAdministrationScope`), sin cambiar los contratos REST de E1. La propuesta provisional de E1 (todos los usuarios `user`) se sustituye en el issue 0080 (Identity) y 0081 (Storage). Ver [authorization.md §7.5](../modules/authorization.md#75-asignaciones-de-admin)

**Dónde impacta**: ADR-0007, E1 (0016, 0026), E3 (0079, 0080, 0081)

### Q20

**Resuelta** (2026-11-04, PR #8): puede haber varios `superadmin`; solo un superadmin promueve a otro; siempre debe quedar al menos uno activo; nadie se degrada ni se desactiva a sí mismo. Ya lo especificaban 0026 y 0033 (`last_superadmin`, `cannot_change_own_role`, `cannot_deactivate_self`); se actualiza el texto de identity.md §2.3 y de los issues 0016 y 0026

**Dónde impacta**: ADR-0007, E1 (0026, 0033)

### Q21

**Resuelta** (2026-11-04, PR #8): dependencia aprobada `Konscious.Security.Cryptography.Argon2` con m = 64 MiB, t = 3, p = 1, configurables. Aplicado en identity.md §4 y §8 y el issue 0018

**Dónde impacta**: ADR-0003, E1 (0018)

### Q22

**Resuelta** (2026-11-04, PR #8): dependencia aprobada `angular-auth-oidc-client`. Aplicado en el issue 0035

**Dónde impacta**: ADR-0003, E1 (0035)

### Q23

**Resuelta** (2026-11-04, PR #8): el asistente de primer arranque exige un **código de instalación de un solo uso** que se imprime en los logs del contenedor. Mecanismo (decisión del agente): 12 símbolos Crockford base32, solo en memoria y regenerado en cada arranque mientras el primer arranque esté pendiente, escrito en la salida estándar y no por `ILogger` (no llega a los logs exportados), `403 installation_code_invalid`. Aplicado en identity.md §3.1, §4, §5, §6.2, §9 y §10.1 y los issues 0021, 0035 y 0039

**Dónde impacta**: ADR-0018, E1 (0021, 0035)

### Q24

**Resuelta** (E3, PR #5): al emitir un Token, cada `scopeNodeId` debe existir y estar activo (`400 invalid_scope`) y el emisor debe tener `token.issue` sobre él (`403 node_action_denied`); las `scopeActions` no se recortan en la emisión porque en cada uso se aplica la intersección con el usuario. Issue 0088, [authorization.md §7.8](../modules/authorization.md#78-emisión-de-tokens-q24)

**Dónde impacta**: ADR-0007, E1 (0030), E3 (0088)

### Q25

**Resuelta con condición** (2026-11-04, PR #8): el formato de los scopes de Nodos y acciones para clientes MCP (scopes por acción con restricción por Nodo en el consentimiento, o exigir un Token opaco) se decide en **E8** con el resultado de S2. Las acciones sensibles quedan fuera de los Tokens y del OAuth de IA ([ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)). Sigue pendiente para E8, desde Q26, con qué principal se ejecuta una acción sensible aprobada. **Aplicada en E8** (2026-11-11, decisión del usuario en la entrevista de E8): el usuario elige en la pantalla de consentimiento las carpetas (Nodos) y las acciones que concede a un cliente OAuth, como al emitir un Token de IA; se guarda como **concesión de cliente** por usuario y cliente (`ScopeNodeIds`, `ScopeActions`), ligada a la Sesión `OAuthClient` con el claim `dc_grant`, leída en cada petición y revocable o editable desde la PWA; Authorization aplica a esas Sesiones el filtro de alcance de los Tokens (`OutOfClientGrant`); scope OAuth nuevo `dc.mcp` con `resource` obligatorio (RFC 8707) y audiencia del recurso MCP, y metadatos de recurso protegido (RFC 9728). Registrado en [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md); [identity.md §15](../modules/identity.md#15-ampliaciones-de-e8), [authorization.md §16](../modules/authorization.md#16-ampliaciones-de-e8), [mcp.md §3](../modules/mcp.md#3-autenticación-y-autorización-oauth-para-mcp) e issues 0259–0263, 0265, 0293 y 0294. El registro de clientes sigue condicionado a S2 (Q16)

**Dónde impacta**: ADR-0008, ADR-0009, ADR-0024, E8

### Q26

**Resuelta** (2026-11-04, PR #4): una IA conectada por OAuth tiene **el mismo límite que los Tokens de IA** (opción (c), sin plazo). Las acciones sensibles (`share`, `admin`, `token.issue`) y las tools MCP `manage_user`, `set_acl`, `issue_token` y `configure_replication` **no** entran en Tokens ni en el OAuth de clientes de IA; el scope `dc.api` de E1 las excluye. Si la IA las pide, pasan por **Approvals** (aprobación humana fuera de banda); el detalle del flujo y de las tools se especifica en E8. Aplicado en identity.md (§5, §6.8, §10.7), 0022 (`CurrentPrincipal.SessionKind`), 0030, 0032, 0038, 0039 y, en E2, 0049 (storage.md §5.1). **Pendiente para E8**: definir con qué principal se ejecuta una acción sensible una vez aprobada (el humano que aprueba, el cliente en nombre del usuario o un principal de sistema auditado). Las Sesiones `Device` se tratan en Q49 (resuelta: tampoco las ejercen). **Discrepancia registrada, sin editar ADR-0009**: su contexto ("todo lo que puede hacer un usuario") y su catálogo incluyen esas tools como ejecutables por la IA; con esta decisión solo son ejecutables tras aprobación humana. Resuelta en el PR #8 con [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) (`Aceptado`), que complementa a ADR-0009 sin editarlo. **Aplicada en E8** (2026-11-11, decisión del usuario en la entrevista de E8): la acción aprobada se ejecuta **con la identidad del humano que aprueba**, en su Sesión `Pwa` y con sus permisos; la auditoría enlaza la solicitud de la IA; si quien aprueba no tiene permiso, la acción falla. Solo aprueba el **dueño** del Token o de la conexión OAuth, en una Sesión `Pwa`; el superadmin ve todas pero no aprueba en nombre de otro. Caducidad de **1 hora**; bandeja de aprobaciones con contador en la PWA (push y webhooks en E9). Crear, editar y borrar Jobs también pasa por aprobación. Mecanismo (decisiones del agente): los objetivos tienen que estar en el alcance de la credencial de la IA al pedir y al aprobar, parámetros con hash canónico y huella de los objetivos contra el TOCTOU, transición atómica de un solo uso, resultado sin secretos para la IA. Registrado en [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md); [approvals.md](../modules/approvals.md) e issues 0269–0274 y 0283–0292

**Dónde impacta**: ADR-0009, E1 (0022, 0030, 0032, 0038, 0039), E2 (0049), E8

### Q27

**Resuelta** (2026-11-04, PR #4) por Q36, que la concreta: mecanismo común de eventos en proceso sin outbox (ver Q36)

**Dónde impacta**: ADR-0002, E1, E2

### Q28

**Resuelta** (2026-11-04, PR #8): las claves de OpenIddict y el anillo de Data Protection se guardan en PostgreSQL; se aprueba la dependencia `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`. **E10** decide si el dump de BD del export DR excluye o cifra esas tablas. Aplicado en identity.md §9, el issue 0022 y la hoja de ruta (E10). **Cómo lo aplica E10** (2026-11-23, decisión del usuario): el volcado **excluye** esas tablas y al restaurar se regeneran; además excluye las demás con secretos según un catálogo por módulo blindado por un test ([ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), [identity.md §17](../modules/identity.md#17-ampliaciones-de-e10), issues 0359, 0372 y 0398; también excluye los hashes de contraseña, Q127)

**Dónde impacta**: ADR-0003, ADR-0008, ADR-0014, ADR-0019, E1 (0022), E10

### Q29

**Resuelta** (2026-11-04, PR #8): E10 define el puerto `IReplicationTarget`, `ReplicationBinding` y `ReplicaState` mínimos y el adaptador `LocalDisk`; E11 añade el adaptador S3 y la UI genérica. Aplicado en la [hoja de ruta](../roadmap.md). **Cómo lo aplica E10** (2026-11-23): puerto con sesión por Ejecución en [ADR-0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md) (complementa a ADR-0015); `ReplicationBinding` = raíces del perfil y `ReplicaState` de `LocalDisk` = el manifiesto del disco ([replication.md §2 y §3](../modules/replication.md#3-puertos), issues 0349–0355). **Cómo lo aplica E11** (2026-11-23): adaptador S3 con el estado de réplica en tablas del esquema `replication`, vínculos con pauta propia, lector `IReplicaReader` aditivo y UI genérica por descriptor ([ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), [replication-s3.md](../modules/replication-s3.md), issues 0399–0447)

**Dónde impacta**: ADR-0015, ADR-0019, E10, E11

### Q30

**Resuelta** (2026-11-04, PR #8): desde E1 el Host sirve la salida de `ng build` en el mismo origen que la API; el contenedor nginx del issue 0014 queda solo como alternativa de pruebas. Aplicado en identity.md §6.4, la arquitectura §1 y los issues 0012, 0014, 0023 y 0035

**Dónde impacta**: ADR-0003, ADR-0018, E0 (0014), E1 (0035)

### Q31

**Resuelta** (2026-11-04, PR #8): Token, Sesión, Familia de refresh tokens, Invitación, Código de vinculación y Cliente OAuth se añaden a la sección de identidad del [glosario](01-glosario.md#identidad-y-permisos), con enlace a identity.md

**Dónde impacta**: Glosario

### Q32

**Resuelta** (2026-11-04, PR #4): (1) se aprueba el comando de recuperación fuera de banda en el contenedor (`identity recover --user`, [issue 0040](../../issues/01-identidad/0040-recuperar-el-acceso-del-superadmin-con-un-comando-fuera-de-banda.md)), solo para superadmins y auditado; (2) en el perfil expuesto a Internet (ADR-0018), fallos contados por cuenta + dirección de origen **además de por cuenta** ([issue 0073](../../issues/01-identidad/0073-bloquear-por-cuenta-y-direccion-de-origen-en-el-perfil-expuesto-a-internet.md), ajuste `LockoutScope`): el par se bloquea a los 5 fallos y la cuenta con un umbral más alto (50, configurable, confirmado por el usuario en el PR #8), con IPv6 agrupada por /64. La política de bloqueo del usuario (5 intentos, duración configurable) no cambia. Activar ese modo requiere Q35 (resuelta en el PR #8: proxies de confianza en 0012, del que 0073 pasa a depender)

**Dónde impacta**: E1 (0016, 0023, 0027, 0040, 0073), ADR-0018

### Q33

**Resuelta** (2026-11-04, PR #8): `RefreshReuseLeeway` = 0 s por defecto; la PWA coordina el refresco entre pestañas con **Web Locks**; las Sesiones `Device` tienen una gracia propia de **10 s** (`DeviceRefreshReuseLeeway`; la cifra es una propuesta local que el usuario aprobó, a revisar con el spike S3). Para que la gracia no deje dos cadenas válidas, cada canje de R1 dentro de ella se serializa por familia (bloqueo de la fila de R1 o compare-and-swap sobre su «sucesor vigente») y marca como canjeados (no revocados) **todos** los refresh emitidos antes desde R1; si alguno de ellos ya se había canjeado de verdad, el canje es reutilización y se revoca la familia, y presentar más tarde un hermano marcado también lo es. Solo sobrevive la cadena más reciente (revisión del PR #8; mecanismo: decisión del agente). Los agentes (E6, E7) deben descartar la respuesta de un refresh cancelado por timeout. Aplicado en identity.md §6.5 y §8 y los issues 0019, 0024, 0029, 0034 (que implementa la gracia de `Device` y la cadena única, movidas desde 0029) y 0035

**Dónde impacta**: E1 (0019, 0024, 0029, 0034, 0035), S3

### Q34

**Resuelta** (2026-11-04, decisión del usuario): revincular un Dispositivo en `relink_required` **reutiliza el mismo `Device`**: se emite una credencial nueva sobre él y conserva su `DeviceId`, su `DeviceRoot`, sus Jobs y su historial; no se crea otro `Device` ni quedan Dispositivos abandonados ni `DeviceRoot` duplicados. Mecanismo (decisión del agente, [identity.md §6.6](../modules/identity.md#66-vinculación-de-dispositivos)): el **propietario** pide en la PWA un código de revinculación para ese Dispositivo (`POST /api/devices/link-codes` con `{deviceId}`; `404 device_not_found` si no existe o es de otro usuario, también para admin y superadmin; `409 device_not_relink_required` si está activo o revocado); el código fija el Dispositivo (el agente no envía ningún identificador) y al canjearlo se comprueba otra vez el estado, el usuario y la plataforma (`invalid_grant` si no); no se publica `DeviceLinked`. Un Dispositivo revocado sigue sin poder volver: se vincula como `Device` nuevo. Aplicado en identity.md (§2, §5, §6.5, §6.6, §7, §10.5), storage.md §6.3 y los issues 0028, 0029 (pasa a M), 0037, 0039 y 0054

**Dónde impacta**: E1 (0028, 0029, 0037, 0039), E2 (0054), E4, E6, E7

### Q35

**Resuelta** (2026-11-04, PR #8): `ForwardedHeaders` desactivado por defecto; con el perfil `proxy`, activado solo para los `KnownProxies`/`KnownNetworks` declarados en configuración (el Host no arranca si se activa sin ellos: decisión del agente). En el perfil `proxy`, Caddy tiene una IP fija declarada en `KnownProxies` (no la subred) y `ForwardLimit = 1`; `LockoutScope = AccountAndSourceAddress` exige `ForwardedHeaders` activado con proxies declarados (revisión del PR #8). El límite de 10 peticiones/min sigue siendo una propuesta local. Aplicado en identity.md §8 y §9 y los issues 0012 (donde se configura), 0019, 0023, 0039 y 0073, que queda desbloqueado y pasa a depender de 0012

**Dónde impacta**: ADR-0018, E0 (0012), E1 (0019, 0023, 0039, 0073)

### Q36

**Resuelta** (2026-11-04, PR #4; concreta Q27): cada módulo define en su `Contracts` sus eventos y su interfaz de manejador (`IIdentityEventHandler<T>`, `IStorageEventHandler<T>`); el publicador del módulo despacha en proceso, **tras el commit**, a los manejadores registrados en DI; el fallo de un manejador se registra y no afecta al caso de uso; los manejadores son **idempotentes** y cada consumidor tiene una **reconciliación periódica** que repara los eventos perdidos (Storage: `ReconcileWithIdentity`). **Sin outbox**: si el proceso cae entre el commit y el despacho, el evento se pierde hasta la reconciliación. Consecuencia para E4: los consumidores que no puedan reconciliarse (p. ej. cancelar Ejecuciones) deben diseñar su propia reconciliación a partir del estado de los otros módulos. Implementado por el issue 0048

**Dónde impacta**: ADR-0002, E1, E2 (0048, 0051, 0054, 0067), E4

### Q37

**Resuelta** (2026-11-04, PR #4): el puerto `IAuthorizationService` en `Authorization.Contracts` es el **definitivo**, con una implementación **provisional** en el módulo Authorization (issue 0049): propietario del Espacio (todo), `superadmin` (todo, auditado en Espacios ajenos), `admin` sobre Espacios propios o de usuarios `user`, Tokens (scopes ∩ usuario) y Dispositivos (como su usuario) limitados por subárbol; el resto, denegado. Las operaciones globales exigen sesión interactiva y rol. E3 sustituye la implementación sin tocar a los llamantes. **Riesgo aceptado hasta E3**: un `admin` ve (y administra) los Espacios de cualquier `user` sin que ese acceso quede auditado. **Riesgo cerrado por E3** (PR #5): la implementación definitiva (issue 0077) quita esa regla; un `admin` solo accede a los Espacios asignados y ese acceso se audita (`authorization.admin.access`); lo verifica 0096

**Dónde impacta**: ADR-0007, E2 (0049 y siguientes), E3

### Q38

**Resuelta, se especifica en E5** (2026-11-04, PR #8): lo decidido es que mover entre Espacios se permitirá y se especifica en E5. **Propuesta de partida para E5** (no cerrada): movimiento atómico de metadatos; `move` sobre el origen y `write` sobre el destino; comprobación de la cuota del Espacio de destino con el tamaño lógico del subárbol y traspaso entre los dos `UsageCounter(Space)` en la misma transacción (la cuota de usuario no cambia); las ACE propias viajan con el subárbol; confirmación si la política de versionado del destino es más estricta. E2 mantiene `409 cross_space_move_not_supported` hasta entonces. **Restricción para E5** (revisión del PR #8): el movimiento entre Espacios debe respetar la regla anti-blanqueo de ADR-0023 (regla 4): un admin no puede mover un subárbol de un Espacio que tiene asignado a uno del que sea propietario (ni, por la misma razón, a uno que alcance solo por su propietario). Aplicado en storage.md §1 y §2.2, authorization.md §1, §2.1 y §13, los issues 0041, 0053 y 0076 y la hoja de ruta (E5). **Aplicado en E5** (2026-11-07, PR #12): el usuario aceptó la propuesta de partida y añadió que no se mueven entre Espacios `DeviceRoot` ni Nodos dentro de un `DeviceRoot`; sustituye a `409 cross_space_move_not_supported` y respeta el orden global de bloqueos y la reserva de cuota de E4. Especificado en [storage.md §12.1](../modules/storage.md#121-mover-nodos-entre-espacios-q38) y [authorization.md §14.2](../modules/authorization.md#142-movimiento-entre-espacios-q38); issues 0143, 0144, 0155 y 0173. Cómo se concreta la regla anti-blanqueo queda en Q86

**Dónde impacta**: E2 (0041, 0053), E3 (0076), E5

### Q39

**Resuelta** (2026-11-04, PR #4): registrada en [ADR-0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md) (`Propuesto`; pasa a `Aceptado` en el PR #8 con Q40; complementa a ADR-0004 sin editarlo): política de versionado por Espacio con override por carpeta heredado por su subárbol; la Versión actual nunca se purga por retención (10 Versiones / 90 días solo para las anteriores); sin versionado, la nueva Versión reemplaza a la actual; `TrashDays` solo por Espacio. El cómputo de los 90 días desde `SupersededAt` figura en el ADR como propuesta pendiente de Q40, que la confirma

**Dónde impacta**: ADR-0004, ADR-0021, Glosario ("Política de retención"), E2 ([storage.md §2.5](../modules/storage.md#25-política-de-versionado-retención-y-herencia))

### Q40

**Resuelta** (2026-11-04, PR #8): los 90 días de retención se cuentan desde `SupersededAt`. [ADR-0004](../adr/0004-versionado-en-dominio-cas.md) y [ADR-0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md) pasan a `Aceptado` (solo cambia su línea de estado; el punto de ADR-0021 que marcaba el cómputo como propuesta pendiente coincide con la decisión). Aplicado en storage.md §2.5 y el issue 0042

**Dónde impacta**: ADR-0004, ADR-0021, E2 (0042, 0060)

### Q41

**Resuelta** (2026-11-04, PR #4), con condición: **SkiaSharp** (MIT) para JPEG, PNG y WebP (dependencia aprobada); **Magick.NET** para HEIC **solo si el spike 0065 lo valida**, revisando en el spike su licencia y el tamaño que añade a la imagen. Si no se valida, HEIC queda `Unsupported` (icono genérico). ImageSharp deja de ser candidata

**Dónde impacta**: ADR-0003, E2 (0065, 0066)

### Q42

**Resuelta** (2026-11-04, PR #4): **sin borrado definitivo de usuarios en el MVP**. Los usuarios solo se desactivan; su fila se conserva para la autoría de las Versiones y la auditoría. Se retiran del backlog los issues 0070 (estado `Purged`, lápida, `IIdentityUserLifecycle`) y 0072 (`DELETE /api/admin/users/{id}`) sin renumerar los demás. Se mantienen la reasignación de los Espacios de un usuario desactivado (0069) y la eliminación de Espacios (0068). El borrado definitivo puede retomarse más adelante (ver "Fuera del MVP")

**Dónde impacta**: E1 (dominio de Identity), E2 (0068, 0069)

### Q43

**Resuelta** (2026-11-04, decisión del usuario): E2 audita **cada Versión** (`storage.version.created`, una entrada por alta, también en los backups); la retención y la caducidad de la papelera siguen auditándose agregadas por pasada. Solo se agregará por Ejecución si el volumen lo exige, y eso se decide en E3 o E4 **con mediciones** (la retención de auditoría de E3, issue 0098, ya acota el crecimiento; el resumen por Ejecución, si hace falta, es de E4)

**Dónde impacta**: E2 (0055, 0071), E3 (0089, 0098), E4

### Q44

**Resuelta** (2026-11-04, decisión del usuario): al vincular un Dispositivo, su `DeviceRoot` se crea en la **raíz del Espacio personal** del usuario, con el **nombre del Dispositivo** (sufijo ` (2)`, ` (3)`… si colisiona, decisión local que se mantiene), y **se puede mover después dentro del mismo Espacio** con `MoveNode` (0053); movido, sigue siendo el `DeviceRoot` de ese Dispositivo en ese Espacio (`EnsureDeviceRoot` y la reconciliación lo encuentran por Espacio y Dispositivo, no por ruta, y no crean otro). Renombrar o revocar el Dispositivo no toca su `DeviceRoot`. La creación bajo el destino de un Job (un `DeviceRoot` por Espacio y Dispositivo) queda como está especificada para E4 en [storage.md §6.3](../modules/storage.md#63-deviceroot-automático). Con Q34 resuelta, revincular no crea otro `DeviceRoot`

**Dónde impacta**: E2 (0053, 0054), E4

### Q45

**Resuelta** (2026-11-04, PR #8): E2 define el punto de extensión `IBlobHoldProvider` en `Storage.Contracts` sin implementaciones; E10/E11 lo implementan si necesitan retener Blobs. Aplicado en storage.md §3.3 y §6.9 y el issue 0063. **Cómo lo aplica E10** (2026-11-23, decisión del usuario): `LocalDisk` **no** lo implementa; el export copia lo que existe al ejecutarse ([storage.md §16.1](../modules/storage.md#161-lecturas-del-export)). **Cómo lo aplica E11** (2026-11-23, decisión del usuario): el S3 **sí** lo implementa, solo para los Blobs purgados antes de llegar a un Destino S3 activo, 14 días como mucho y con topes por Destino ([ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), [storage.md §17](../modules/storage.md#17-ampliaciones-de-e11), issue 0420)

**Dónde impacta**: ADR-0004, ADR-0015, ADR-0019, E2 (0063), E10, E11

### Q46

**Resuelta con condición** (2026-11-04, PR #8): se mantiene la propuesta P1/P2 del issue 0001 (`OpenReadAsync` → `BlobNotFoundException`, `DeleteAsync` idempotente, `ListAsync` sin paginación) hasta que S1 concluya; si S1 cambia el puerto, ADR nuevo que complemente a ADR-0005 y se ajustan 0046, 0057 y 0063. Aplicado en storage.md §3.2 y §11 y los issues 0001, 0046 y 0063

**Dónde impacta**: ADR-0005, S1 (0001, 0002), E2

### Q47

**Resuelta** (2026-11-04, PR #8): el Espacio personal nace sin cuota propia (`QuotaBytes = null`) y lo limita la cuota del usuario; `DefaultUserQuotaBytes` es null salvo configuración. Aplicado en storage.md §2.6 y los issues 0051 y 0056

**Dónde impacta**: E2 (0051, 0056)

### Q48

**Resuelta** (2026-11-04, PR #8): la propuesta del issue 0068 tal cual (con E3, «admin sobre Espacios de usuarios `user`» pasa a «admin con el Espacio entre sus Espacios asignados», 0081; el Espacio personal lo elimina solo el superadmin, Q67). Aplicado en storage.md §5.2 y el issue 0068

**Dónde impacta**: ADR-0007, E2 (0068), E8

### Q49

**Resuelta** (2026-11-04, decisión del usuario): una Sesión `Device` **no** ejerce `share`, `admin` ni `token.issue`, tampoco en su `DeviceRoot`: se le deniegan igual que a los Tokens y al OAuth de clientes de IA (Q26). Un agente de backup no las necesita y su credencial es de larga duración. Regla firme en [authorization.md §5.1](../modules/authorization.md#51-pasos) (paso 3.1, tabla A) y en [storage.md §5.1](../modules/storage.md#51-autorización-en-e2-provisional) (regla 2 de la política provisional de 0049); la aplica el issue 0078

**Dónde impacta**: ADR-0007, E1, E2 (0049), E3 (0078), E4

### Q50

**Resuelta** (2026-11-04, PR #8): [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) (`Aceptado`, complementa a ADR-0007 sin editarlo) registra que el propietario del Espacio es inmune a `deny` en su Espacio, el orden de los filtros de [authorization.md §5.1](../modules/authorization.md#51-pasos), que el admin asignado también es inmune a `deny`, y las reglas de E3 resueltas en Q53, Q58, Q60, Q61 y Q63. Referenciado en authorization.md y en los issues 0075, 0077, 0079, 0081–0085 y 0090

**Dónde impacta**: ADR-0007, ADR-0023, E3 (0075, 0077)

### Q51

**Resuelta** (2026-11-04, PR #8): el principal de una ACE es solo usuario o grupo. Corregida la [arquitectura §3](03-arquitectura-propuesta.md#3-modelo-de-datos-núcleo) y la entrada ACE del glosario

**Dónde impacta**: ADR-0007, E3 (0074, 0076)

### Q52

**Resuelta** (2026-11-04, PR #8): asignación automática (`Origin = CreatedByAdmin`, auditada) al crear un usuario `user` o un Espacio; sin reparación por reconciliación. Con Q53, la asignación de un usuario creado da también acceso a sus Espacios. Aplicado en authorization.md §7.5 y los issues 0080 y 0081

**Dónde impacta**: ADR-0007, E1 (0025), E2 (0048: `UserCreated.CreatedBy`; 0050), E3 (0080, 0081: `SpaceCreated.CreatedByUserId`)

### Q53

**Resuelta, cambia lo especificado en E3** (2026-11-04, PR #8): asignar un usuario a un admin le da acceso a los Espacios de ese usuario: cuentan como asignados al admin, **de forma dinámica** (se calcula al autorizar, sin filas nuevas), los Espacios cuyo **propietario actual** es un usuario asignado, **incluidos el Espacio personal y sus `DeviceRoot`**. Se pierde al retirar la asignación o al cambiar el propietario. Cuenta para el acceso a Nodos (inmune a `deny`, auditado con `Details.via = owner`) y para `CanAdministerSpaceAsync`. Se mantienen Q58 (el admin no se nombra propietario) y Q52. Correcciones de la revisión del PR #8 (decisiones del usuario): esta base solo vale en una Sesión `Pwa` del admin (no en sus Tokens, Sesiones `OAuthClient` ni Dispositivos); un admin no cambia el propietario ni reasigna Espacios hacia un usuario que tiene asignado (`403 owner_change_requires_superadmin`), para que no «blanquee» un Espacio asignado; retirar la asignación explícita de un Espacio que sigue alcanzando por su propietario responde `409 space_reachable_via_user`; eliminar o reasignar el Espacio personal lo hace solo el superadmin (Q67). Aplicado en ADR-0023, authorization.md (§1, §3.3, §3.4, §5.1, §5.2, §5.4, §5.5, §7.5, §7.6, §7.10, §8.4, §10.3, §12.2, §13), storage.md §5.1, la arquitectura §4 (regla 2), el glosario (Admin delegado) y los issues 0068, 0069, 0075, 0077, 0079 (consulta nueva `IStorageQueries.ListSpaceIdsOwnedByAsync`, `origin: owner_assigned`), 0078, 0080, 0081, 0082, 0089, 0090 y 0095

**Dónde impacta**: ADR-0007, ADR-0023, E2 (0068, 0069), E3 (0075, 0077, 0079, 0081, 0082, 0090)

### Q54

**Resuelta** (2026-11-04, PR #8): se acepta y se documenta: mover exige `move` sobre el Nodo y `write` sobre el destino; `move` se concede con cuidado (las plantillas solo lo incluyen en Editor y Gestor). Aplicado en [authorization.md §5.3](../modules/authorization.md#53-consecuencias-del-modelo-documentadas-no-son-errores)

**Dónde impacta**: ADR-0007, E2 (0053), E3

### Q55

**Resuelta** (2026-11-04, PR #8): E3 no cambia los listados de Storage; **E5** decide si filtra los hijos por `read` y recorta las migas. Aplicado en authorization.md §5.3 y el issue 0087. **Aplicado en E5** (2026-11-07, PR #12): **filtrar y recortar**. El servidor oculta en los listados los hijos sin `read` y las migas muestran «…» hasta el primer antepasado legible; a lo compartido se llega por «Compartido conmigo» (0087). También se recortan la papelera, la búsqueda y el ZIP. Especificado en [storage.md §12.2](../modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55); issues 0139, 0154 y 0176 (rendimiento sobre la medición de 0094). El `404` en lugar de `403` queda en Q90

**Dónde impacta**: E2 (0052), E3 (0087, 0094), E5

### Q56

**Resuelta con condición** (2026-11-04, PR #8): caché solo por petición; una caché global solo si la medición de 0094 no cumple los objetivos (p95 ≤ 10 ms por decisión y ≤ 100 ms por lote de 500 hijos). Las mediciones de 0094 se anotarán en esta fila. **Medición de 0176** (2026-12-23; 4 núcleos, 15,7 GiB, PostgreSQL 17.12, 110 502 Nodos, 200 repeticiones, dos ejecuciones; p95 en ms): `ListChildren` de 500 por ACL **154 y 140** (objetivo 150), con el atajo por base 17 y 16 (50); `GetNode` a profundidad 64 por ACL 33 y 32 (50); búsqueda «fot» por ACL 211 y 195 (300); preparación de un ZIP de 10 000 ficheros por ACL 645 y 626 (5000). Tercera ejecución tras Q143: listado por ACL 138, búsqueda por ACL 188, ZIP por ACL 650. El listado por ACL queda al límite y PostgreSQL no siempre elige el índice trigram en la búsqueda (no en las dos primeras, sí en la tercera): ver [Q143](#q143)

**Dónde impacta**: ADR-0007, E3 (0094)

### Q57

**Resuelta** (2026-11-04, PR #8): propuesta por defecto de 0090, ampliada con Q53: un admin ve las entradas de sus Espacios asignados (también los de propietario asignado, calculados al consultar) y las que tienen como principal o como objetivo a uno de sus usuarios asignados o a él mismo; las de sistema, solo el superadmin. Aplicado en authorization.md §8.4 y los issues 0089 y 0090

**Dónde impacta**: ADR-0007, E3 (0089, 0090)

### Q58

**Resuelta** (2026-11-04, PR #8): sin ACE automática para el propietario anterior; un admin no puede nombrarse propietario (`403 cannot_take_ownership`) ni ser destino de una reasignación; el superadmin sí, con auditoría. Registrado en ADR-0023; aplicado en authorization.md §7.6 y los issues 0069, 0081 y 0082

**Dónde impacta**: ADR-0007, ADR-0023, E2 (0050, 0069), E3 (0081, 0082)

### Q59

**Resuelta** (2026-11-04, PR #8): `GET /api/directory/principals` para cualquier sesión interactiva (propuesta de 0087)

**Dónde impacta**: E3 (0087), E5

### Q60

**Resuelta** (2026-11-04, PR #8): única excepción a `ace_affects_self`: el propietario puede poner o quitar ACEs de **grupos** de los que es miembro en su propio Espacio; las ACEs individuales propias están prohibidas a todos. Registrado en ADR-0023; aplicado en [authorization.md §7.1](../modules/authorization.md#71-conceder-o-modificar-una-ace-setace) y el issue 0084

**Dónde impacta**: ADR-0007, ADR-0023, E3 (0084)

### Q61

**Resuelta** (2026-11-04, PR #8): se acepta y se documenta que el admin gestione la pertenencia a sus grupos sin el `share` limitado; **nadie puede añadirse a sí mismo a un grupo** (`403 cannot_add_self`), superadmin incluido. Registrado en ADR-0023; aplicado en authorization.md §6, §7.4 y §10.2 y los issues 0083 y 0095. El caso simétrico, quitarse a sí mismo, lo resuelve Q68 (`403 cannot_remove_self`)

**Dónde impacta**: ADR-0007, ADR-0023, E3 (0083, 0095)

### Q62

**Resuelta** (2026-11-04, PR #8): se acepta (instancia familiar, todo auditado). La PWA (E5) avisará al usuario de que su contraseña la restableció un admin, y la consulta de auditoría (0090) permite filtrar las acciones de un admin sobre los usuarios que él creó (`targetCreatedBy`). Nombrar propietario de un Espacio, o destino de una reasignación, a un usuario que el admin tiene asignado (por ejemplo un «usuario títere») lo tiene que hacer el superadmin (`403 owner_change_requires_superadmin`, revisión del PR #8), así que el admin no puede «blanquear» por esa vía un Espacio que le asignaron. Queda el riesgo de entrar **como** el títere, también tras perder la asignación: se acepta y se audita. Aplicado en identity.md §6.3, authorization.md §7.1, §7.5, §7.6 y §8.4 y los issues 0084 y 0090. **Aplicado en E5** (2026-11-07, PR #12): tras el primer inicio de sesión después de un restablecimiento hecho por un admin, la PWA avisa con quién y cuándo hasta que el usuario lo marca como leído; también aparece en «Mi cuenta», en la actividad reciente de seguridad. Especificado en [identity.md §12.1](../modules/identity.md#121-aviso-de-restablecimiento-por-un-admin-q62); issues 0151 y 0172

**Dónde impacta**: ADR-0007, E1 (0025, 0027), E3 (0079, 0080, 0081, 0082, 0084, 0090), E5

### Q63

**Resuelta** (2026-11-04, PR #8): restablecer la herencia exige el `share` limitado sobre `Allow ∪ Deny` de las ACEs que se reactivarían (ya aplicado en 0085). Registrado en ADR-0023

**Dónde impacta**: ADR-0007, ADR-0023, E3 (0085)

### Q64

**Resuelta** (2026-11-04, PR #8): `CredentialId` se fija de forma condicional (`WHERE CredentialId IS NULL AND RevokedAt IS NULL`) y se anula solo si coincide con la Sesión implicada en la reutilización. Si la actualización condicional no afecta a ninguna fila, se revoca la Sesión recién emitida y el canje responde `invalid_grant` (decisión del agente). Aplicado en [identity.md §6.5](../modules/identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización) y los issues 0029 (escenarios) y 0034

**Dónde impacta**: E1 (0029, 0034), Q33, Q34

### Q65

**Resuelta** (2026-11-04, PR #8): se documenta que un código de revinculación da acceso al `DeviceRoot` completo y que la comprobación de plataforma no es un control de seguridad; la pantalla de Dispositivos avisa «si sospechas un robo, revoca el Dispositivo en lugar de revincularlo». Aplicado en [identity.md §6.6](../modules/identity.md#66-vinculación-de-dispositivos) y los issues 0029, 0037 y 0039

**Dónde impacta**: E1 (0028, 0029, 0037, 0039), Q34

### Q66

**Resuelta** (2026-11-04, PR #8; concreta Q15): la lista local de contraseñas comunes son las **100 000 más comunes de SecLists** (licencia MIT), como recurso del ensamblado de `Identity.Infrastructure`, comparadas sin distinguir mayúsculas tras NFKC. Aplicado en identity.md §4 y el issue 0018

**Dónde impacta**: ADR-0003, E1 (0018)

### Q67

**Resuelta: no** (2026-11-04, PR #8): eliminar (0068) o reasignar (0069/0081) el Espacio personal de un usuario desactivado lo hace **solo el superadmin**, aunque el admin acceda a él por Q53. Aplicado en ADR-0023 (regla 3), authorization.md §7.5 y §12.2, storage.md §6.11–§6.12 y los issues 0068, 0069, 0079 y 0081. Planteamiento original: con Q53 los Espacios de un usuario asignado «cuentan como asignados» al admin, también su Espacio personal. Leído al pie de la letra, el admin puede, una vez desactivado ese usuario, **eliminar** su Espacio personal (0068) o **reasignarlo** (0069), cosa que antes solo podía el superadmin (o un admin con ese Espacio asignado explícitamente). El usuario decidió el acceso, pero no habló de estas operaciones destructivas. **Propuesta por defecto** (aplicada de forma provisional y revertida en este mismo PR): sí, cuentan para todo lo que da un Espacio asignado. Alternativa: el acceso por propietario cubre los Nodos y la cuota, pero eliminar o reasignar el Espacio personal sigue exigiendo superadmin o asignación explícita del Espacio. El usuario eligió una variante más estricta: solo el superadmin

**Dónde impacta**: ADR-0023, E2 (0068, 0069), E3 (0079, 0081)

### Q68

**Resuelta** (2026-11-04, PR #8): nadie se quita a sí mismo de un grupo (`403 cannot_remove_self`), superadmin incluido. Aplicado en ADR-0023 (regla 7), authorization.md §6, §7.4 y §10.2 y los issues 0083 y 0095. Planteamiento original: `RemoveGroupMember` deja que un admin quite a cualquier miembro de un grupo que gestiona, también a sí mismo si es miembro (el superadmin puede haberlo añadido). Si el grupo tiene una ACE con `deny` en un Nodo cercano, salir del grupo puede concederle acceso por una ACE más lejana ([authorization.md §5.3](../modules/authorization.md#53-consecuencias-del-modelo-documentadas-no-son-errores)); `cannot_add_self` no lo cubre. **Propuesta por defecto** (la elegida): prohibir también que alguien se quite a sí mismo de un grupo (`403 cannot_remove_self`), superadmin incluido, por coherencia con Q61 y `ace_affects_self`. Alternativa: permitirlo

**Dónde impacta**: ADR-0007, ADR-0023, E3 (0083)

### Q69

**Resuelta** (2026-11-06, PR #10): el propietario puede **forzar `RelinkRequired`** desde la PWA («este equipo no llegó a conectarse») cuando el agente pierde la respuesta del canje de vinculación o de revinculación. Anula `CredentialId` (actualización condicional), revoca su Sesión y lo audita como `identity.device.relink_forced`; después se revincula sobre el mismo `Device` y su `DeviceRoot`. Solo con sesión interactiva del propietario: el admin gestor y el superadmin reciben `404 device_not_found`, igual que con el código de revinculación, y siguen pudiendo revocar (decisión del agente, coherente con la regla actual de 0029). En la revisión del PR #10 (decisiones del agente): se revoca solo la Sesión que era la vigente, y Backup cierra las Ejecuciones que empezaron antes de `RelinkedAt` aunque la revinculación sea rápida (0122). Aplicado en [identity.md §2.3, §5, §6.5, §6.6, §7.2 y §10.5](../modules/identity.md#66-vinculación-de-dispositivos), el issue nuevo [0135](../../issues/01-identidad/0135-forzar-la-revinculacion-de-un-dispositivo-desde-la-pwa.md) (endpoint `POST /api/devices/{id}/force-relink` y acción en la PWA; no cabía en 0029 sin pasar de M) y las referencias de 0029, 0034 y 0037

**Dónde impacta**: E1 (0029, 0034, 0037, 0135), Q34, Q64

### Q70

**Resuelta** (2026-11-06, PR #10): **sí**, el control total del superadmin (base `Superadmin`) solo vale en Sesiones `Pwa`; sus Tokens, Sesiones `OAuthClient` y Dispositivos se evalúan con la propiedad, la ACL y los scopes, como los de cualquier usuario, y no auditan `storage.superadmin.access`. ADR-0023 (regla 1) no se edita: su regla 1.2 la precisa [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md) (`Aceptado`). Aplicado en [authorization.md §5.1 (paso 4), §5.2 (tablas A y B), §11 y §13](../modules/authorization.md#51-pasos), la [arquitectura §4](03-arquitectura-propuesta.md#4-autorización), storage.md §5.1, backup.md §2.2, los issues 0075 (tabla de verdad, oráculo y propiedades), 0077 (excepción en la regresión de 0049), 0078, 0092 y 0109, y `docs/prompts/implementacion-local-e3.md`

**Dónde impacta**: ADR-0007, ADR-0023, ADR-0025, E3 (0075, 0077, 0078, 0092), E4 (0109), E8

### Q71

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: `link` solo si el usuario del Dispositivo ya tiene alguna Versión con ese Blob; si no, `upload`. El almacenamiento sigue deduplicando entre usuarios (`StoreBlobAsync` devuelve `AlreadyPresent`); solo cambia que se transfieren los bytes. ADR-0004 y ADR-0013 no se editan: [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md) (`Aceptado`) los complementa y matiza la «deduplicación entre dispositivos y usuarios» (de almacenamiento, no de transferencia). Aplicado en los issues 0103 y 0112, backup.md §2.4, §6.4, §10 y §13, storage.md §6.5 y §11, y la [arquitectura §5.1](03-arquitectura-propuesta.md#51-backup-incremental-dispositivo--servidor). Planteamiento original: con solo conocer el hash, un Dispositivo podría saber si otro usuario tiene un fichero y obtener su contenido

**Dónde impacta**: ADR-0004, ADR-0013, ADR-0026, E2, E4 (0103, 0112)

### Q72

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: al crear un Job se reutiliza el `DeviceRoot` que el Dispositivo ya tenga en el Espacio del destino, también si está fuera de la carpeta elegida, y la respuesta lo avisa (`deviceRootReused`, `deviceRootPath`); en la creación se autorizan `backup.manage` y `write` sobre ese `DeviceRoot` con la semántica del Dispositivo (sin las bases `AdminAssignment` ni, por Q70, `Superadmin`), de modo que el Job falle al crearse y no en cada Ejecución. Aplicado en el issue 0109 y backup.md §2.2 y §6.1

**Dónde impacta**: E4 (0109), E5, storage.md §6.3, Q44

### Q73

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: crear un Job o cambiar su destino exige `backup.manage` **y** `write` sobre el destino (`403 node_action_denied`). Aplicado en el issue 0109 y backup.md §2.2 y §5.1

**Dónde impacta**: ADR-0007, E4 (0109)

### Q74

**Resuelta** (2026-11-06, PR #10): solo el propietario del Dispositivo gestiona sus Jobs (crear, editar, borrar, activar o desactivar, «ejecutar ahora», cancelar Ejecuciones y confirmar o rechazar borrados masivos), en sesión interactiva; el `superadmin` y el `admin` gestor solo leen Jobs, Ejecuciones e informes. **Única excepción**, la de Q82: el superadmin puede cancelar Ejecuciones. Aplicado en los issues 0109 (escenario de superadmin y admin gestor), 0121 (no confirman ni rechazan borrados masivos) y 0127, y backup.md §2.2, §5.1 y §13. Si «solo leen» incluye los borrados masivos pendientes queda en Q83

**Dónde impacta**: ADR-0007, ADR-0023, E4 (0109, 0121, 0127), E5

### Q75

**Resuelta, cambia lo especificado** (2026-11-06, PR #10): hay borrado masivo si en una Ejecución se borran **más de 100 ficheros, o más del 20 % de un origen que tenga al menos 50 ficheros**: con 10 ficheros, borrar 5 no pide nada; con 200, borrar 60 sí. Si se supera, quedan pendientes **todos** los borrados de la Ejecución. Las tres cifras son configurables (`MassDeletionMaxFiles`, `MassDeletionMaxPercent` y el ajuste nuevo `MassDeletionMinSourceFiles`). Los `File` activos del origen se cuentan al cerrar el plan, **antes de la fase de `link`**, para que reflejen lo que había en el servidor antes de esta Ejecución: mover 30 de 60 ficheros y añadir 100 que ya existían da 30 / 60 = 50 % y pide confirmación (precisión del usuario en la revisión del PR #10; `BackupRun.SourceActiveFilesAtClose`). Aplicado en backup.md §2.1, §2.6, §6.5, §6.6, §6.10, §9 y §13, los issues 0104 (`MassDeletionPolicy` y sus bordes) y 0121, y `docs/prompts/implementacion-local-e4.md`

**Dónde impacta**: E4 (0104, 0121), E5

### Q76

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: las 60 peticiones por minuto y Dispositivo cubren `/api/backup/*`; tus y `/api/uploads/*` tienen un límite aparte de 600 por minuto y Dispositivo que no cuenta los `PATCH`. La cifra de 600 se revisa con S3 (0132). Aplicado en el issue 0126, backup.md §9 y §13, protocolo-backup.md §3 y el issue 0132

**Dónde impacta**: ADR-0018, E4 (0126, 0132), S3

### Q77

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: como mucho 8 subidas abiertas y 20 GiB de staging por Dispositivo, además del espacio libre global de 5 GiB; son propuestas locales que se revisan con S3. Aplicado en el issue 0115, ingest.md §6.2, §8 y §11 y el issue 0132

**Dónde impacta**: E4 (0115, 0132), S3

### Q78

**Resuelta** (2026-11-06, PR #10): se confirma la regla aplicada. Limpia el atraso de un Job una Ejecución `Completed`, o una `CompletedWithErrors` en la que se confirmó al menos un `link` o una subida, o en la que todo era `unchanged` y ninguna entrada terminó en `denied`. Aplicado en los issues 0119 y 0125 y backup.md §6.9 y §13

**Dónde impacta**: E4 (0119, 0125), E9

### Q79

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: los metadatos tus de ADR-0012 son obligatorios en la creación (`400 upload_metadata_missing`). Aplicado en el issue 0115 e ingest.md §6.2 y §11. **Nota (2026-11-24, auditoría de coherencia)**: son los **cinco** de ADR-0012 más `uploadId` ([ADR-0047](../adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md)), no «seis» de ADR-0012

**Dónde impacta**: ADR-0012, E4 (0115), E6, E7

### Q80

**Resuelta** (2026-11-06, PR #10), tal como estaba aplicada: la reserva es una garantía; las partes ya reservadas se respetan aunque un admin baje la cuota durante la Ejecución, y solo las Versiones nuevas sin reserva ven la cuota nueva. Aplicado en el issue 0101, [storage.md §2.7](../modules/storage.md#27-reservas-de-cuota-e4), backup.md §2.5 y la arquitectura §5.5b

**Dónde impacta**: E2 (storage.md §2.7), E4 (0101, 0129)

### Q81

**Resuelta** (2026-11-06, PR #10): se reescribe la [arquitectura §5.5b](03-arquitectura-propuesta.md#55b-cuotas-y-miniaturas) para que describa el plan completo con reserva: al cerrar el plan, `507 quota_exceeded` antes de transferir nada si no cabe entero; si cabe, reserva en los dos contadores. `quota_exceeded` por entrada queda solo para las altas que pierden su reserva (caducada o liberada). Se quita la nota de discrepancia. Sin ADR afectado

**Dónde impacta**: Arquitectura §5.5b, E4 (0113)

### Q82

**Resuelta** (2026-11-06, PR #10): solo cuenta como actividad el progreso real (lotes, cierre, `replan`, `complete`, `PATCH` con bytes, `finalize`) y `MaxRunDuration` = 7 días (confirmado). Además del propietario del Dispositivo, **el superadmin puede cancelar cualquier Ejecución**, solo en Sesión `Pwa`, para liberar cuota: `EndReason = cancelled_by_superadmin`, auditoría `backup.run.cancelled_by_superadmin` además de `backup.run.finished`. El propietario del Espacio de destino **no** puede (`404 run_not_found`); el admin gestor, que ya lee la Ejecución, recibe `403 run_not_manageable` (decisión del agente en la revisión del PR #10). En un Dispositivo propio del superadmin es una cancelación normal del propietario. Aplicado en los issues 0123 y 0127 (que pasa de S a M), las notas de 0111, backup.md §2.2, §2.3, §5.1, §5.2, §8, §9, §10 y §13, y protocolo-backup.md §3 y §6. Cómo encuentra el superadmin las Ejecuciones que retienen cuota de un Espacio queda en Q84

**Dónde impacta**: E4 (0111, 0123, 0127), E5, storage.md §2.7

### Q83

**Resuelta** (2026-11-06, PR #11; precisa Q74): los borrados masivos pendientes (`GET /api/backup/jobs/{id}/pending-deletions` y `GET /api/backup/pending-deletions/{id}`, con las rutas de los Nodos que se borrarían) **solo los ve el propietario** del Dispositivo, como ya especifica 0121. El `superadmin` y el `admin` gestor ven en el informe de la Ejecución el contador `deletionPending`, sin la lista de rutas (coherente con omitir `clientPath` a quien no es el propietario). Sin cambios en 0121 ni en 0127

**Dónde impacta**: E4 (0121, 0127), E5

### Q84

**Resuelta** (2026-11-06, PR #11; consecuencia de Q82): la consulta de «Ejecuciones activas con reserva por Espacio y por usuario» (solo `superadmin` en Sesión `Pwa`) **la especifica E5** junto con la pantalla de cuotas; E4 no cambia (hoy solo lista Ejecuciones por Job, `GET /api/backup/jobs/{id}/runs`, y Jobs por usuario). Cancelar solo libera la reserva de esa Ejecución, porque el agente puede volver a abrir otra y reservar; para un efecto duradero, el superadmin ajusta la cuota del Espacio o del usuario, o revoca el Dispositivo (decisión del usuario, 2026-11-06; backup.md §10). Registrado en el alcance de E5 en el [roadmap](../roadmap.md). **Especificado en E5** (PR #12): consulta del superadmin en Sesión `Pwa` en la pantalla de cuotas, con acceso a cancelar ([backup.md §14.1](../modules/backup.md#141-ejecuciones-activas-con-reserva-de-cuota-q84); issues 0149 y 0165)

**Dónde impacta**: E4 (0127), E5, storage.md §2.7

### Q85

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se aprueba **`tus-js-client`** (MIT, el cliente de referencia) detrás de la interfaz `TusUploader`, en lugar del cliente propio. Como ADR-0027 no aprobaba dependencias de tus y un ADR aceptado no se edita, la aprobación se registra en [ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md), que complementa a ADR-0027. Aplicado en [pwa.md §2.1, §5.3, §11 y §13](../modules/pwa.md#53-cliente-tus) (adaptador `TusJsClientUploader`: sin guardar nada en `localStorage`, *bearer* en `onBeforeRequest`, reintentos y respuestas propias del servidor), ingest.md §11, el issue 0158 y `implementacion-local-e5.md`. Planteamiento original: **Cliente tus de la PWA.** ADR-0027 no aprobaba ninguna biblioteca para tus en el navegador; la propuesta aplicada era un cliente propio mínimo sin dependencias detrás de `TusUploader`, y la alternativa, `tus-js-client` detrás de la misma interfaz

**Dónde impacta**: E5 (0158), [pwa.md §5.3](../modules/pwa.md#53-cliente-tus), ADR-0030

### Q86

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se confirma la regla del **mismo propietario actual**: con base `AdminAssignment` en el origen, el Espacio destino tiene que tener el mismo propietario actual que el de origen; si no, `403 move_requires_superadmin`, comprobada otra vez bajo el bloqueo de las filas `Space` (B4). Sin cambios de fondo; con Q87 la regla mira las bases de las dos decisiones del origen (`move` y `delete`). Aplicado en [storage.md §12.1](../modules/storage.md#121-mover-nodos-entre-espacios-q38) (regla 3 y paso 3 del flujo), authorization.md §13 y §14.2 y el issue 0143. Planteamiento original: **Regla anti-blanqueo al mover entre Espacios.** Q38 pedía que un admin no moviera un subárbol de un Espacio asignado a uno propio o que alcanzara solo por su propietario; la propuesta aplicada cubría esos dos casos y también un destino ajeno con `write` por ACL; la alternativa era prohibir solo los dos casos literales. Con D4 (decisión del usuario), tampoco se mueve nada desde otro Espacio hacia dentro de un `DeviceRoot`

**Dónde impacta**: E5 (0143, 0155), [storage.md §12.1](../modules/storage.md#121-mover-nodos-entre-espacios-q38), ADR-0023

### Q87

**Resuelta** (2026-11-07, PR #13, decisión del usuario; **cambia lo aplicado**): para mover **entre Espacios** se exige **`move` + `delete` sobre el origen** y `write` sobre el destino. Dentro del mismo Espacio no cambia nada (`move` + `write`, Q54). Sin `delete`, `403 node_action_denied` (o `404` sin `read`, Q90) y auditoría con la acción `delete`. La regla anti-blanqueo (Q86) mira las bases de las dos decisiones y se repite bajo el bloqueo como antes. Aplicado en [storage.md §5.2, §12.1 y §12.8](../modules/storage.md#121-mover-nodos-entre-espacios-q38), [authorization.md §14.2](../modules/authorization.md#142-movimiento-entre-espacios-q38), [pwa.md §4](../modules/pwa.md#4-explorador) (el selector solo ofrece otros Espacios con `delete`) y los issues 0143, 0155, 0162 y 0173, con escenarios de denegación por falta de `delete`. Planteamiento original: **¿Exigir `delete` en el origen para mover entre Espacios?** Mover a otro Espacio saca el contenido del Espacio de origen y de su cuota, algo parecido a borrarlo; la propuesta aplicada era solo `move` + `write`, documentado como consecuencia, y la alternativa conservadora, exigir además `delete`

**Dónde impacta**: E5 (0143, 0155, 0162, 0173), [storage.md §12.1](../modules/storage.md#121-mover-nodos-entre-espacios-q38), [authorization.md §14.2](../modules/authorization.md#142-movimiento-entre-espacios-q38)

### Q88

**Resuelta** (2026-11-07, revisión del PR #12, decisión del usuario D3): se aceptan los tickets de descarga y deben ser **cortos**: los `attachment` (descargas y ZIP) son de un solo uso y tienen que empezar en 60 s; los `inline` (vista previa) viven como mucho 1 h, con su caducidad por inactividad. El proxy no debe registrar la ruta ni la *query* de `/api/content/*` (nota a ADR-0018 en [storage.md §12.4](../modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga) y en la [guía de despliegue](../../deploy/README.md#proxy-inverso-y-tickets-de-descarga), sin editar el ADR). Aplicado en 0141, 0142 y 0157. Planteamiento original: **Cómo carga el navegador el contenido sin `Authorization`.** Con el access token solo en memoria, `<video>`, `<audio>`, el visor de PDF, las descargas y el ZIP no pueden enviar la cabecera. **Propuesta por defecto (aplicada)**: **tickets de descarga** de un solo propósito en la URL (`/api/content/{ticket}`): 256 bits, solo su hash en memoria, ligados a la Sesión, un Nodo y una Versión, caducidad por inactividad (10 min) y absoluta (8 h), autorización y comprobación de la Sesión en cada petición, ruta redactada en los logs. Alternativas: una cookie de sesión solo para contenido (`SameSite=Strict`), o un *service worker* que añada la cabecera (choca con «el *service worker* solo cachea el armazón» y es frágil con el de Angular)

**Dónde impacta**: E5 (0141, 0142, 0157), [storage.md §12.4](../modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)

### Q89

**Resuelta** (2026-11-07, PR #13, decisión del usuario; **cambia lo aplicado**): una subida **interactiva** con «nueva Versión» pasa **siempre** a ser la Versión actual, aunque su `SourceMTime` sea anterior a la actual; el backup mantiene la regla de E2 por fecha. Mecanismo (decisión del agente): `CommitVersionRequest.MakeCurrent` (aditivo, por defecto `false`) que solo pone Ingest en las subidas interactivas; si la clave no es ya la mayor, se guarda `SourceMTime = max(ahora, SourceMTime de la actual + 1 µs)` (como al restaurar), así que la regla «la actual es la de clave mayor» sigue sin excepciones y la retención por antigüedad, el desempate y la resolución de conflictos de 0055 siguen valiendo; `Unchanged` solo si el Blob es el de la actual. Desaparecen el aviso «Se guardó como versión anterior» y «Hacerla actual» (N15). Aplicado en [storage.md §2.4, §5.2, §6.5, §12.6 y §12.8](../modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas), ingest.md §11 y §12.5, [pwa.md §5.1](../modules/pwa.md#51-flujo) y los issues 0145, 0147 y 0159, con escenarios nuevos. Planteamiento original: **Subida desde la PWA de un fichero más antiguo que la Versión actual.** Con la regla de E2 se guardaba como no actual; la propuesta aplicada mantenía la regla y ofrecía «Hacerla actual» en la PWA, y la alternativa era que las subidas interactivas pasaran siempre a ser la actual

**Dónde impacta**: E5 (0145, 0147, 0159), [storage.md §12.6](../modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)

### Q90

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se confirma el **`404` sin `read` para todo identificador de Nodo** de una petición, sin excepciones (también `permissions/mine`, el `parentId` destino de `PATCH`, `targetFolderId`, `/acl`, `/permissions`, la subida interactiva y `path-lookup`); con `read`, `403`; la auditoría registra el motivo real. Sin cambios en lo aplicado: [storage.md §12.2](../modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55) pasa a «confirmado», authorization.md §13, issues 0139 y 0148 sin cambios. Planteamiento original: **`404` en lugar de `403` en lecturas sin acceso.** Con Q55 los listados ya no revelaban nombres, pero las rutas de un Nodo respondían `403` a quien no podía leerlo, lo que confirmaba que existía; la propuesta aplicada era el `404` (ampliado a todo identificador de Nodo en la revisión del PR #12, N4, con cursores cifrados, B1) y la alternativa, mantener el `403` de E2. Cambia los escenarios de lectura de 0052, 0057, 0061, 0066, 0084, 0085 y 0086 (los actualiza 0139; ampliado en la auditoría de coherencia del 2026-11-24, I15)

**Dónde impacta**: E2 (0052, 0057, 0061, 0066), E3 (0084, 0085, 0086), E5 (0139, 0175), [storage.md §12.2](../modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)

### Q91

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se confirma que el catálogo editable son **solo las categorías de los ejemplos del usuario** ([settings.md §2](../modules/settings.md#2-catálogo-de-ajustes)); la retención de la auditoría queda fuera (D1). Sin cambios en lo aplicado: settings.md §2 y §12 anotan que Q91 está resuelta; ADR-0029 no se edita (su «punto pendiente» queda resuelto por esta fila). Planteamiento original: **Catálogo de ajustes editables desde la PWA.** El usuario dio ejemplos (cuotas por defecto, papelera, retención, umbrales de borrado masivo, política de bloqueo, límites de tus y ZIP); la propuesta aplicada era solo esas categorías, con el resto (duraciones de tokens, Sesiones, Invitaciones y Códigos, Argon2, `LockoutScope`, límites de peticiones, `StagingMinFreeBytes`, intervalos de mantenimiento y límites del protocolo) en configuración; la alternativa, incluir también las duraciones de Sesiones e Invitaciones. D1 (revisión del PR #12) ya había excluido `Audit:RetentionDays`

**Dónde impacta**: E5 (0138, 0167), ADR-0029

### Q92

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se confirma el puerto aparte **`IBlobStoreCapacityProbe`**: con FileSystem, el disco real; con S3, «no disponible» **hasta que S1 decida el motor** (0002). Sin cambios en lo aplicado: [storage.md §12.7](../modules/storage.md#127-capacidad-del-almacén-de-blobs-panel-de-salud) pasa a «confirmado» y pwa.md §13; issues 0150 y 0168 sin cambios. Planteamiento original: **Disco del almacén de Blobs con el adaptador S3 en el panel de salud.** El protocolo S3 no da la capacidad del motor y `IBlobStore` no se cambia (Q46); la alternativa era consultar la API de administración de SeaweedFS o RustFS cuando S1 decida el motor

**Dónde impacta**: E5 (0150, 0168), S1, [storage.md §12.7](../modules/storage.md#127-capacidad-del-almacén-de-blobs-panel-de-salud)

### Q93

**Resuelta** (2026-11-07, PR #13, decisión del usuario): se confirma que en las subidas interactivas **el hash del cliente es opcional** y el servidor recalcula el SHA-256 ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md), que no se edita: su «punto pendiente» queda resuelto por esta fila). Sin cambios en lo aplicado: ingest.md §11 y §12.1, pwa.md §5.3 y §13 y el issue 0158 la marcan como resuelta; 0146 y 0147 sin cambios. Planteamiento original: **Subida interactiva sin hash del cliente.** ADR-0012 pide el SHA-256 esperado en los metadatos tus y el navegador no puede calcularlo en streaming sin una biblioteca; la propuesta aplicada era el hash opcional, con la integridad de la transferencia apoyada en TLS y en los desplazamientos de tus, y la alternativa, una biblioteca de hash en WebAssembly obligatoria

**Dónde impacta**: E5 (0146, 0147, 0158), ADR-0012, ADR-0028

### Q94

**Resuelta** (2026-11-09, PR #15, decisión del usuario; **cambia lo aplicado**): se aprueban, además de `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData` y WiX (herramienta), **`System.CommandLine`** para el CLI (solo en `DeviceCloud.Agent.Pc`) y **`Microsoft.Extensions.FileSystemGlobbing`** para los filtros (solo en `Agent.Pc.Core`, detrás del envoltorio `JobFilterMatcher`). El log a ficheros sigue siendo propio y mínimo, sin Serilog; `minisign` sigue siendo una herramienta y no una dependencia. La biblioteca de *glob* no cubre toda la semántica de E4: trata `?` como literal y no garantiza los nombres de Linux con `\`, así que el envoltorio los evalúa con una comparación propia por segmentos; las mayúsculas se fijan con `StringComparison` según la plataforma, sin `include` se usa `**/*` y un `exclude` que casa con una carpeta excluye su subárbol (decisiones del agente). Sin ADR nuevo: ADR-0031 no enumera dependencias del agente (a diferencia de ADR-0027 con Q85 y ADR-0030); la lista queda en [agente-pc.md §2.5](../modules/agente-pc.md#25-dependencias-aprobadas-q94). Aplicado en agente-pc.md §2.2, §2.5, §4.3, §8.1, §15, §16 y §18, cliente-dotnet.md y los issues 0186, 0192, 0195, 0196, 0203, 0205, 0207, 0219 y 0220. Planteamiento original: **Dependencias nuevas del agente PC.** Ningún ADR aprueba paquetes para el agente. La propuesta aplicada (conservadora) era: se aprueban solo las que exigen decisiones ya tomadas: `Microsoft.Data.Sqlite` (índice local en SQLite, ADR-0011/ADR-0031), `System.Security.Cryptography.ProtectedData` (DPAPI, decisión del usuario para E6) y **WiX Toolset** (MSI, decisión del usuario; versión fijada al implementar tras revisar su licencia, que desde la v6 incluye una cuota de mantenimiento para usos comerciales). El analizador de argumentos del CLI, el *glob* de los filtros y el log a ficheros se hacen sin dependencias. Alternativas: `System.CommandLine` para el CLI, `Microsoft.Extensions.FileSystemGlobbing` para los filtros y Serilog para el log. Con Q98 resuelta (U3), `minisign` se usa como **herramienta** (firma en la release, verificación por el usuario y por `install.sh`), no como dependencia del código; el agente no verifica firmas para no añadir una biblioteca de Ed25519

**Dónde impacta**: E6 (0186, 0192, 0195, 0196, 0203, 0207, 0209, 0219), [agente-pc.md §2](../modules/agente-pc.md#2-arquitectura-hexagonal-del-agente)

### Q95

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma el **cliente tus propio sobre `HttpClient`** en `DeviceCloud.Client`, que sigue sin paquetes fuera de .NET. Sin cambios en lo aplicado: [cliente-dotnet.md §1 y §5](../modules/cliente-dotnet.md#5-cliente-tus) y los issues 0187 y 0190 la marcan como confirmada. Planteamiento original: **Cliente tus de `DeviceCloud.Client`.** No hay un cliente tus .NET de referencia mantenido. La propuesta aplicada (conservadora) era: implementación propia sobre `HttpClient` (creación, `PATCH` por trozos, `HEAD`, reanudación, finalización), probada con la suite `TusServerContract` de E4; el cliente tus de pruebas de 0115 puede pasar a usarla. Alternativa: aprobar una biblioteca de terceros detrás de `ITusUploader`

**Dónde impacta**: E6 (0190), [cliente-dotnet.md §5](../modules/cliente-dotnet.md#5-cliente-tus)

### Q96

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma la **tarea programada** y, si Windows la deniega, la clave **`HKCU\…\Run`**; **nunca se pide administrador**. Sin cambios en lo aplicado: [agente-pc.md §2.4](../modules/agente-pc.md#24-adaptadores-por-plataforma) y los issues 0195, 0207 y 0213 la marcan como confirmada; ADR-0031 no se edita. Planteamiento original: **Arranque en Windows si la tarea programada exige administrador.** El usuario decidió una tarea programada oculta al iniciar sesión, instalada por un MSI sin administrador; en algunas configuraciones Windows no deja a un usuario estándar crear una tarea con desencadenador de inicio de sesión. La propuesta aplicada era intentar la tarea y, si Windows la deniega, usar la clave `Run` de `HKCU` con el mismo ejecutable y el mismo modo oculto (sin reinicio automático ante fallo), y decirlo en `status`. Se comprueba en el runner de Windows (0213). Alternativa: exigir administrador solo para crear la tarea

**Dónde impacta**: E6 (0195, 0207, 0213), ADR-0031

### Q97

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma que el **catálogo y los paquetes solo se descargan con Sesión `Pwa` o `Device`**. Sin cambios en lo aplicado: [backup.md §15.3](../modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente) y el issue 0181 la marcan como confirmada. Planteamiento original: **¿Descarga de los paquetes del agente con o sin sesión?** La propuesta aplicada (conservadora) era: catálogo y paquetes solo con Sesión `Pwa` o `Device`; la PWA descarga con `fetch` y `Authorization` y guarda el `Blob`, y el `install.sh` comprueba el SHA-256 que el usuario copia de la PWA (**cambiado en la revisión del PR #14** por la decisión U3 de Q98: ya no hay `--sha256`; la autenticidad la da la firma minisign y el SHA-256 solo detecta corrupción). Alternativa: descarga pública (más cómoda para instalar con `curl` en un PC sin navegador, a cambio de revelar la versión del servidor a cualquiera que lo alcance)

**Dónde impacta**: E6 (0181, 0208, 0210), [backup.md §15.3](../modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente)

### Q98

**Resuelta** (2026-11-09, revisión del PR #14, decisión del usuario U3): los `.deb`, `tar.gz` y MSI se firman con **minisign**. La clave privada la custodia el usuario fuera del repositorio; la pública se publica en la página de instalación de la PWA y en la documentación, y queda fija en el `install.sh` (verifica con `minisign` las actualizaciones antes de extraerlas) y en el agente (`devicecloud-agent version` la muestra; el agente no verifica firmas porque .NET no trae Ed25519). Las instrucciones piden verificar la firma antes de extraer o ejecutar; el SHA-256 del catálogo queda solo como comprobación de corrupción (se quita `install.sh --sha256`). Authenticode es opcional. Q97 y Q99 no cambian (las `.minisig` se sirven con los paquetes y van en la imagen). Aplicado en ADR-0031, [agente-pc.md §10, §11 y §14](../modules/agente-pc.md#10-actualización-y-compatibilidad), [backup.md §15.3](../modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente), pwa.md §14 y los issues 0203, 0207–0210 y 0215. Planteamiento original: **Firma de los paquetes del agente.** El usuario pidió integridad con el hash publicado por el servidor «y firma si procede». Firmar el MSI con Authenticode exige un certificado de firma de código (de pago) y firmar el `.deb` y el `tar.gz` exige custodiar una clave fuera del repositorio. **Propuesta por defecto (aplicada)**: sin firma en el MVP; integridad con el SHA-256 del catálogo servido por TLS y mostrado en la PWA (Windows mostrará el aviso de SmartScreen de editor desconocido). Alternativas: Authenticode con un certificado del usuario y firma GPG o minisign de los paquetes de Linux

**Dónde impacta**: E6 (0209), ADR-0031

### Q99

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma que los paquetes van **dentro de la imagen del servidor** de la misma versión. Sin cambios en lo aplicado: [backup.md §15.3](../modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente) y el issue 0209 la marcan como confirmada (pasar a un volumen montado exigiría una decisión nueva). Planteamiento original: **¿Dónde viven los paquetes que sirve el servidor?** La propuesta aplicada era: dentro de la imagen del servidor de la misma versión (`/app/agent-packages`, unos 200 MB más, a medir), generados por el pipeline de release: el servidor siempre sirve la versión compatible consigo mismo. Alternativa: un volumen montado que el usuario rellena con los paquetes de la release (imagen más pequeña, un paso manual más al actualizar)

**Dónde impacta**: E6 (0181, 0209), [backup.md §15.3](../modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente)

### Q100

**Resuelta** (2026-11-09, PR #15, decisión del usuario; **cambia lo aplicado**): el **servidor rechaza las rutas UNC** de Windows al crear o editar un Job con `400 invalid_client_path` y `reason: "network_path_not_supported"` (campo `reason` aditivo; los demás errores de formato llevan `reason: "invalid_format"`), y la PWA lo explica en el formulario. El agente sigue omitiendo con `client_source_unsupported` las letras de unidad de red y los montajes de red, que el servidor no puede detectar, y por defensa una ruta UNC que ya estuviera guardada. Se editan los issues de E5 0148 y 0169 (integrados y sin implementar) con una nota «Cambio de Q100» y escenarios nuevos, en lugar de crear un issue de E6, porque es la misma regla del mismo validador y de la misma tabla de casos y ninguno pasa de su tamaño (decisión del agente). Aplicado en [backup.md §14.3](../modules/backup.md#143-formato-de-las-rutas-de-los-orígenes), protocolo-backup.md §6, [agente-pc.md §1, §4.7 y §18](../modules/agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes), pwa.md §9 y §14, `implementacion-local-e5.md`, `implementacion-local-e6.md` y los issues 0148, 0169, 0194, 0197 y 0213. Planteamiento original: **Unidades de red en los orígenes de Windows.** La validación de E5 (0148, [backup.md §14.3](../modules/backup.md#143-formato-de-las-rutas-de-los-orígenes)) admite rutas UNC, pero el usuario dejó las unidades de red fuera del MVP del agente. **Propuesta por defecto (aplicada, conservadora)**: el servidor no cambia y el agente omite los orígenes en unidades de red (UNC, letras de red, montajes `nfs`/`cifs`/`sshfs`…) con `client_source_unsupported` y sin borrados. Alternativa: que el servidor rechace las rutas UNC al crear o editar Jobs (cambia el contrato de 0148 y las pantallas de 0169)

**Dónde impacta**: E6 (0194, 0197), E5 (0148, 0169)

### Q101

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma que **`unlink` deja el Dispositivo en `relink_required`**, `--revoke` lo revoca y `--local-only` solo borra lo local. Sin cambios en lo aplicado: [identity.md §13](../modules/identity.md#13-ampliaciones-de-e6), agente-pc.md §7.3 y los issues 0182 y 0220 la marcan como confirmada. Planteamiento original: **Qué hace `unlink`.** Hasta E5 una Sesión `Device` solo podía revocar su propia Sesión, lo que deja el Dispositivo `active` con una credencial muerta. La propuesta aplicada era: endpoint nuevo `POST /api/devices/me/unlink`: por defecto deja el Dispositivo en `relink_required` (se revincula sobre el mismo `Device`, Q34) y con `--revoke` lo revoca; `--local-only` borra solo la credencial local. Riesgo aceptado: una credencial robada puede desvincular o revocar su propio Dispositivo. Alternativa: `unlink` solo local, con revocación desde la PWA

**Dónde impacta**: E6 (0182, 0220), [identity.md §13](../modules/identity.md#13-ampliaciones-de-e6)

### Q102

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma que **lo restaurado conserva la `SourceMTime` de la Versión**, con la precisión N12 (queda `Confirmed` en el índice si su hash es el de la Versión restaurada). Sin cambios en lo aplicado: [agente-pc.md §9](../modules/agente-pc.md#9-restauración) y el issue 0204 la marcan como confirmada. Planteamiento original: **Fecha de lo restaurado y Versiones anteriores restauradas en su sitio.** La propuesta aplicada (conservadora) era: lo restaurado conserva la `SourceMTime` de la Versión. Restaurar en su sitio una Versión anterior no cambia el servidor: el siguiente backup la envía (normalmente `link`) y E2 la guarda como no actual por su fecha, así que la actual del servidor sigue siendo la más reciente. Alternativa: restaurar con la fecha de ahora, para que el siguiente backup la convierta en la actual. **Precisada en la revisión del PR #14 (N12, decisión del agente)**: lo restaurado queda `Confirmed` en el índice si su hash es el de la **Versión restaurada** (actual o anterior), para no crear una Versión duplicada; si se restauró en su sitio una anterior, en el servidor la actual sigue siendo la más reciente

**Dónde impacta**: E6 (0204), [agente-pc.md §9](../modules/agente-pc.md#9-restauración)

### Q103

**Resuelta** (2026-11-09, revisión del PR #14, decisión del usuario U2): `restore --include-trash` lista y descarga **en solo lectura** lo que está en la papelera dentro de los `DeviceRoot` del Dispositivo, sin sacarlo de ella en el servidor. Aplicado en ADR-0032, [protocolo-backup.md §8.3](../modules/protocolo-backup.md#83-restauración-adr-0032), backup.md §15.4, storage.md §13.2, agente-pc.md §9 y los issues 0183–0185, 0204 y 0205. Planteamiento original: **¿Restaurar desde la papelera con el agente?** **Propuesta por defecto (aplicada, conservadora)**: no; el agente solo restaura Nodos activos y la papelera se gestiona desde la PWA (0161). Alternativa: listar también la papelera de sus `DeviceRoot` (solo lectura, sin sacarlos de la papelera)

**Dónde impacta**: E6 (0183, 0184), ADR-0032

### Q104

**Resuelta** (2026-11-09, PR #15, decisión del usuario): se confirma que **no hay selector de carpetas del Dispositivo en E6**; E7 puede añadir el suyo. Sin cambios en lo aplicado: [agente-pc.md §1](../modules/agente-pc.md#1-responsabilidad-y-límites) y los issues 0148 y 0169 la citan. Planteamiento original: **Selector de carpetas del Dispositivo en la PWA.** E5 dejó los orígenes escritos a mano y que «E6 y E7 podrán añadir un selector»; el agente PC no tiene UI ni puerto local. La propuesta aplicada (conservadora) era: sin selector en E6; `devicecloud-agent status` dice si cada origen existe y el informe trae `client_source_not_found`. Alternativa: que el agente publique en el servidor una lista de carpetas de primer nivel (expone la estructura local del equipo)

**Dónde impacta**: E6, E5 (0169), E7

### Q105

**Resuelta** (2026-11-10, PR #17, decisión del usuario): se acepta la **lista mínima** tal como estaba aplicada: Capacitor 8, WorkManager, OkHttp, `androidx.webkit`, `org.json:json` y `kotlinx-coroutines-core` (U4) y, en tests, JUnit 4, Robolectric, AndroidX Test, UI Automator y `mockwebserver`; sin Room, kotlinx.serialization, AppAuth, cliente tus de terceros ni plugins oficiales de Capacitor; la lista de dependencias permitidas por módulo hace fallar la CI ante cualquier otra. Sin cambios en lo aplicado. Planteamiento original: **Dependencias de la app Android.** Ningún ADR enumera las dependencias de la app (ADR-0010 solo nombra Capacitor 8 y WorkManager). **Precisión del usuario (U4, 2026-11-10, revisión del PR #16)**: se añaden a las permitidas de `:engine` el artefacto **`org.json:json`** (como `compileOnly` y de tests, para que el APK use el `org.json` de Android) y **`kotlinx-coroutines-core`**, que el motor JVM necesita de forma explícita; el resto de la pregunta sigue abierto. **Propuesta por defecto (aplicada de forma provisional, conservadora)**: se aprueban solo las que exigen decisiones ya tomadas o el protocolo: Capacitor 8 (`@capacitor/core`, `@capacitor/android`, `@capacitor/cli`), `androidx.work:work-runtime-ktx` (WorkManager, con `kotlinx-coroutines`), **OkHttp** (el `HttpURLConnection` de Android no admite `PATCH`, que tus necesita), `androidx.webkit` (ya la trae Capacitor) y, solo en tests, JUnit 4, Robolectric (decisión del usuario), AndroidX Test, UI Automator y `mockwebserver`. Sin Room (SQLite del *framework*), sin kotlinx.serialization ni Moshi (`org.json`), sin cliente tus de terceros (como Q95), sin AppAuth, sin `@capacitor/app` ni `@capacitor/browser` (un `Intent` y la concha bastan) y sin `androidx.browser`; el emulador de la CI se lanza con el SDK y un *script* propio, sin acciones de terceros. Una lista de dependencias permitidas por módulo hace fallar la CI ante cualquier otra ([app-android.md §2.5](../modules/app-android.md#25-dependencias-q105)). Alternativas: Room, kotlinx.serialization, `tus-java-client`, AppAuth o `@capacitor/browser` con Custom Tabs, o una acción de terceros para el emulador

**Dónde impacta**: E7 (0224, 0225, 0226, 0231, 0232, 0245, 0254), ADR-0010

### Q106

**Resuelta** (2026-11-10, PR #17, decisión del usuario; el inicio de sesión ya lo resolvió U1 con ADR-0034): se acepta que la PWA vaya **empaquetada** en el APK y servida desde `https://localhost`, sin cargar páginas del servidor en el WebView con el puente, y que el servidor admita CORS **solo para ese origen**, en las rutas que se autentican con `Authorization` y en los tickets de contenido, sin credenciales de cookie. Sin cambios en lo aplicado (0223, 0244). Planteamiento original: **Origen de la PWA dentro del APK e inicio de sesión.** **Inicio de sesión resuelto** por el usuario (U1, 2026-11-10, revisión del PR #16): se hace en una **Activity propia con un WebView sin el puente de Capacitor**, en su propio proceso y con su almacén de cookies aislado, que carga `/connect/authorize` del servidor configurado y captura la redirección exacta (`https://app.devicecloud.invalid/oauth/callback`) en `shouldOverrideUrlLoading`, sin salir de la app; se abandonan el navegador del sistema y el esquema privado, apartándose de RFC 8252 por ser un cliente de primera parte ([ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md), que sustituye a ADR-0033 en ese punto; issues 0222 y 0245). **Sigue abierto** solo el origen de la PWA y CORS (con los tickets de contenido añadidos en la revisión, N2). Planteamiento original: ADR-0010 empaqueta la PWA con Capacitor, pero la PWA del navegador vive en el mismo origen que la API (Q30) y su login redirige a `{PublicUrl}/auth/callback`; ningún documento decía desde dónde corre en el APK ni cómo inicia sesión. Cargar el servidor en el WebView (`server.url` o `allowNavigation`) daría acceso al plugin a las páginas del servidor. **Propuesta por defecto (aplicada de forma provisional, conservadora)**: la PWA se **empaqueta** y Capacitor la sirve desde `https://localhost`, sin `allowNavigation` (el puente solo atiende al marco principal de ese origen); el inicio de sesión se hace en el **navegador del sistema** con un cliente OAuth de primera parte nuevo, `devicecloud-android` (público, PKCE, `redirect_uri` `app.devicecloud.android:/oauth/callback`, Sesiones `Pwa`), y el servidor admite **CORS solo para ese origen** y solo en las rutas con `Authorization` (nunca en las de la cookie de autorización). Registrado como punto pendiente de [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md); detalle en [app-android.md §3](../modules/app-android.md#3-la-pwa-dentro-del-apk), [identity.md §14](../modules/identity.md#14-ampliaciones-de-e7) y [pwa.md §15](../modules/pwa.md#15-ampliaciones-de-e7). Alternativas: login dentro del WebView añadiendo el servidor a `allowNavigation` (expone el puente a las páginas del servidor), o cargar la PWA del servidor en el WebView (la PWA se actualiza con el servidor, pero el puente queda expuesto y la URL no se conoce al compilar)

**Dónde impacta**: E7 (0222, 0223, 0244, 0245), ADR-0010, ADR-0033, ADR-0034, Q30

### Q107

**Resuelta** (2026-11-10, PR #17, decisión del usuario): la app confía en las CA del **sistema** y en las **instaladas por el usuario** en Android, sin texto en claro y sin forma de aceptar errores TLS; la PWA explica cómo instalar la CA propia del perfil LAN. Se acepta el riesgo de que cualquier CA instalada por el usuario valga también para la app. Sin cambios en lo aplicado (0226, 0244). Planteamiento original: **Certificados de confianza de la app en el perfil LAN.** ADR-0018 admite un perfil LAN con CA propia (mkcert); el agente PC la añade con `--ca-cert`, pero el WebView de Android solo confía en lo que diga la configuración de seguridad de red, que se fija al compilar. **Propuesta por defecto (aplicada de forma provisional)**: la app confía en las CA del **sistema** y en las **instaladas por el usuario** en Android (`<certificates src="user"/>`), sin texto en claro y sin forma de aceptar errores TLS; la PWA explica cómo instalar la CA propia. Riesgo: cualquier CA que el usuario instale vale también para la app. Registrado como punto pendiente de [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md); detalle en [app-android.md §3.4](../modules/app-android.md#34-url-del-servidor-y-certificados-q107). Alternativas: solo las CA del sistema (el perfil LAN con CA propia no funciona en la app; hay que usar VPN o proxy con un certificado público), o importar la CA en la app y validarla a mano en el WebView y en OkHttp solo para el servidor vinculado (más código propio en una zona delicada)

**Dónde impacta**: E7 (0226, 0244), ADR-0018, ADR-0033

### Q108

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): se aprueba **`MetadataExtractor`** (Apache-2.0) **solo en `Storage.Infrastructure`**, detrás de `IImageMetadataReader`. El adaptador real (0279) deja de esperar y añade a los tests de arquitectura de 0099 una regla **por proyecto**: `MetadataExtractor*` y su dependencia `XmpCore*` (dependencia transitiva cuya licencia hay que confirmar al fijar la versión) solo en `DeviceCloud.Storage.Infrastructure` (0279 pasa a depender de 0099; nota en 0099). Aplicado en [storage.md §14.2](../modules/storage.md#142-exif-q108), [mcp.md §6.2](../modules/mcp.md#62-get_metadata-decisión-del-usuario), `implementacion-local-e8.md` y los issues 0099, 0278 y 0279. Planteamiento original: **Biblioteca para leer el EXIF en `get_metadata`.** Ningún ADR aprobaba una biblioteca de metadatos (SkiaSharp, de Q41, no da el EXIF completo). La propuesta era `MetadataExtractor`; por defecto se aplicó un adaptador nulo (`exifStatus = "unavailable"`, 0278) y 0279 esperaba a la respuesta. Alternativa: un lector propio limitado a JPEG

**Dónde impacta**: E8 (0278, 0279), E0 (0099), [storage.md §14.2](../modules/storage.md#142-exif-q108)

### Q109

**Resuelta** (2026-11-11, PR #19, decisión del usuario): se confirma la propuesta aplicada: **cancelar** una Ejecución, solo con aprobación del dueño (`cancel_backup_run`); **confirmar o rechazar borrados masivos no se expone a la IA**. Sin cambios en lo aplicado: [backup.md §17](../modules/backup.md#17-ampliaciones-de-e8), [mcp.md §4.4](../modules/mcp.md#44-backup-decisión-del-usuario) y los issues 0280 y 0290 la marcan como confirmada; ADR-0036 la llamaba provisional y no se edita. Planteamiento original: **Cancelar Ejecuciones y confirmar borrados masivos desde una IA.** El usuario decidió «no por IA, salvo con aprobación» y pidió al agente la opción conservadora: cancelar solo por aprobación (libera cuota y no borra nada) y los borrados masivos solo en la PWA, donde el propietario ve la lista de rutas (Q83), para que una inyección de prompt no empuje su confirmación. Alternativa: exponer también la confirmación por aprobación con la lista de rutas en la bandeja

**Dónde impacta**: E8 (0280, 0290), [backup.md §17](../modules/backup.md#17-ampliaciones-de-e8), [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md)

### Q110

**Resuelta** (2026-11-11, PR #19, decisión del usuario): se confirma que **`move_node` solo mueve dentro del mismo Espacio**; con destino en otro Espacio responde `cross_space_move_not_allowed`. Sin cambios en lo aplicado: [mcp.md §4.2](../modules/mcp.md#42-operación-directa) y el issue 0302 la marcan como confirmada. Planteamiento original: **`move_node` entre Espacios desde una IA.** Mover a otro Espacio (E5, Q38, Q86, Q87) cambia la cuota, la política de versionado y quién tiene acceso, y exige `delete` en el origen; por defecto se aplicó solo dentro del mismo Espacio. Alternativa: permitirlo con la confirmación en dos capas

**Dónde impacta**: E8 (0281, 0302), [mcp.md §4.2](../modules/mcp.md#42-operación-directa)

### Q111

**Resuelta** (2026-11-11, PR #19, decisión del usuario): se confirma que **`manage_user` solo admite `create` (rol `user`), `deactivate`, `reactivate`, `unlock` y `update_profile`**, siempre por aprobación del dueño. Sin cambios en lo aplicado: [mcp.md §4.5](../modules/mcp.md#45-solo-con-aprobación-fuera-de-banda) y el issue 0289 la marcan como confirmada (con Q117, su aprobación pide además la contraseña). Planteamiento original: **Operaciones de `manage_user`.** ADR-0009 nombra la tool sin detallarla; por defecto se aplicó esa lista, sin cambio de rol, restablecimiento de contraseña ni grupos, que se hacen en la PWA, y con el enlace de la Invitación visible solo para el aprobador. Alternativa: añadir `change_role` y `reset_password` por aprobación

**Dónde impacta**: E8 (0289), [mcp.md §4.5](../modules/mcp.md#45-solo-con-aprobación-fuera-de-banda)

### Q112

**Resuelta** (2026-11-11, revisión del PR #18, decisión del usuario U1): **simetría**. Un Token de IA (`dc_ai_…`) **solo** vale en `/mcp` y la API REST lo rechaza con `401 invalid_token` (`code = token_kind_not_allowed`); una API key solo vale en la API REST (en `/mcp`, `401`). Un cliente OAuth de terceros no puede tener `dc.api` y `dc.mcp` a la vez en `allowedScopes`. Así ninguna credencial de IA llega a `DELETE /api/nodes/{id}` sin la confirmación de MCP. Cambia el contrato de E1 (nota en 0030). Aplicado en [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md), [identity.md §15.3](../modules/identity.md#153-scope-dcmcp-indicadores-de-recurso-y-audiencias), [mcp.md §3.1](../modules/mcp.md#31-credenciales-admitidas) e issues 0261, 0265 y 0296. Planteamiento original: **API keys (`dc_ak_…`) en `/mcp`.** E1 distingue Tokens de tipo `ApiKey` y `Ai`, pero no dice dónde vale cada uno. **Por defecto (aplicada de forma provisional, conservadora)**: `/mcp` solo acepta Tokens de tipo `Ai` (y Sesiones `OAuthClient` con audiencia MCP); una API key recibe `401 invalid_token`. La API REST no cambia (acepta los dos tipos). Así una API key de un script no se convierte en una puerta para un agente de IA, y la auditoría distingue unas y otras (issue 0265). Alternativa: aceptar los dos tipos en `/mcp`

**Dónde impacta**: E8 (0265), [mcp.md §3.1](../modules/mcp.md#31-credenciales-admitidas)

### Q113

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): **el superadmin puede rechazar** solicitudes ajenas como **freno de emergencia**, solo en su Sesión `Pwa`; rechazar nunca ejecuta nada y sigue sin poder aprobarlas (`403 approval_owner_only`). Se audita `approvals.request.rejected_by_superadmin` y el dueño lo ve en su bandeja (`rejectedBySuperadmin` en el resumen, aviso en la lista y el detalle, `acknowledge`); la IA solo ve `rejected`. Issue nuevo 0305 (servidor) y 0306 (PWA, junto con Q117), con notas de cambio en 0272 y 0292. [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) la marcaba como provisional y **no se edita**. Aplicado en [approvals.md §5 y §6.3](../modules/approvals.md#63-rechazar) y [pwa.md §16.2](../modules/pwa.md#162-bandeja-de-aprobaciones). Planteamiento original: **¿Puede el superadmin rechazar (no aprobar) solicitudes de otros?** El usuario decidió que ve las de todos pero no aprueba en nombre de otro; por defecto se aplicó que tampoco las rechaza y que para cortar a una IA ajena usa la desactivación del usuario o la deshabilitación del cliente OAuth (0272). Alternativa: permitirle rechazar como freno de emergencia

**Dónde impacta**: E8 (0272, 0292, 0305, 0306), [approvals.md §5](../modules/approvals.md#5-casos-de-uso), [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md)

### Q114

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): **Tasks para las aprobaciones**. Si el cliente soporta la extensión Tasks (`io.modelcontextprotocol/tasks`), una tool que acaba en solicitud de aprobación devuelve una **tarea** que se completa al aprobar, rechazar o caducar; si no, se mantiene `approval_required` con `get_approval`. Según la documentación del SDK de C# (consultada con ctx7), en modo sin estado el almacén de tareas tiene que ser único y compartido y no aísla por sesión: el estado de la tarea **es la propia solicitud de Approvals** (id de la tarea = `approvalId`, columna `DeliveredAsTask`, sin tabla nueva) y el aislamiento lo da la credencial. La tarea va en `working` y no en `input_required`, que en la extensión significa que responde el cliente (decisión del agente, a revisar con S2). Corregido en la revisión del PR #19 (B2) según la especificación 2026-07-28 (SEP-2663): decide el servidor y solo hay tarea si **la petición** declara la extensión en `_meta["io.modelcontextprotocol/clientCapabilities"].extensions` y la tool acaba en solicitud; el resto, siempre síncrono, sin declaración por tool; mecanismo `CallToolWithAlternateHandler` con *handlers* propios de `tasks/*`. Issue nuevo 0307, que depende de 0003 y 0004; nota en 0286, 0003 y 0299. Aplicado en [mcp.md §5.7](../modules/mcp.md#57-aprobaciones-como-tareas-extensión-tasks-q114) y [approvals.md §6.7](../modules/approvals.md#67-solicitudes-como-tareas-de-mcp-q114). Planteamiento original: **Extensión Tasks de MCP.** ADR-0009 prevé Tasks para las tools largas; en E8 ninguna dura más de 30 s y la espera de una aprobación se consultaba con `get_approval`, así que por defecto E8 no usaba Tasks

**Dónde impacta**: E8 (0286, 0307), S2 (0003, 0004), E10, E11, [mcp.md §1](../modules/mcp.md#1-responsabilidad-y-límites)

### Q115

**Resuelta** (2026-11-11, revisión del PR #18, decisión del usuario U6): **sí**, la propuesta aplicada. Toda conexión OAuth de terceros elige su alcance (Nodos y acciones) en el consentimiento, pida `dc.mcp` o `dc.api`. Al desplegar E8, una migración revoca las Sesiones `OAuthClient` de E1 sin concesión y el cliente vuelve a consentir (0259). Registrado como decisión del usuario en [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md). Planteamiento original: **¿La concesión de alcance vale para todos los clientes de terceros, también los de `dc.api`?** Q25 hablaba de los clientes MCP. **Por defecto (aplicada de forma provisional, conservadora)**: sí; toda Sesión `OAuthClient` de un cliente de terceros va ligada a una concesión con carpetas y acciones, pida `dc.mcp` o `dc.api`, porque Q26 fija para las IA por OAuth el mismo límite que los Tokens de IA, que siempre tienen Nodos. Cambia el consentimiento de E1 (notas de cambio en 0032 y 0038; issues 0259 y 0260). Alternativa: solo para `dc.mcp`, y `dc.api` con todos los permisos del usuario salvo los sensibles, como en E1

**Dónde impacta**: E1 (0032, 0038), E8 (0259, 0260), [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)

### Q116

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): **`read_text` con `offset` y `length`** (en bytes) para leer por tramos de hasta 1 MiB ficheros más grandes. Por defecto lee desde el principio; la respuesta da el tamaño total, `hasMore` y `nextOffset`; desaparece `content_too_large`. Cada tramo es una llamada cara, cuenta en un presupuesto de 64 MiB por hora y credencial (propuesta local) y se audita como lectura (`offset`, `bytesRead`). Los cortes caen en un límite de carácter válido (decisión del agente): la codificación se decide por la cabecera; en UTF-8 el inicio avanza sobre bytes de continuación y el final retrocede antes de una secuencia incompleta; en UTF-16 se alinea a pares de bytes sin partir pares sustitutos; `length` mínimo de 4 KiB para que la lectura encadenada siempre avance. El contenido sigue marcado como no confiable. En la revisión del PR #19 el usuario añadió `expectedVersionId` (D4, 2026-11-11: `version_changed` con `{versionId, size}` si la Versión cambia entre tramos y la IA vuelve a empezar desde 0) y el agente fijó la reserva atómica del presupuesto con devolución de la diferencia (N2). Aplicado en [mcp.md §6.1](../modules/mcp.md#61-read_text-decisión-del-usuario), [storage.md §14.1](../modules/storage.md#141-casos-de-uso-para-mcp) y el issue 0277 (sigue en M). Planteamiento original: **`read_text` con ficheros de más de 1 MiB.** Por defecto se aplicó `content_too_large` sin devolver una parte; la alternativa eran los tramos

**Dónde impacta**: E8 (0277), [mcp.md §6.1](../modules/mcp.md#61-read_text-decisión-del-usuario)

### Q117

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): **reautenticación para aprobar operaciones sensibles**: `set_acl`, `issue_token`, `manage_user` (y `configure_replication` cuando exista) piden la contraseña otra vez y, por decisión del usuario en la revisión del PR #19 (D1, 2026-11-11), también crear y editar Jobs (`create_backup_job`, `update_backup_job`); las demás aprobaciones no. El usuario confirmó el mecanismo (D2). Mecanismo (decisión del agente, registrado en [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): `POST /api/auth/reauthenticate` en Sesión `Pwa` verifica la contraseña con el bloqueo por fallos y el límite de peticiones de E1 y emite una **prueba** aleatoria de un solo uso, de 5 minutos (propuesta local), ligada a la Sesión y a la solicitud; Approvals la consume con `IReauthenticationVerifier` antes de transicionar. Se descarta el *step-up* de OIDC (`prompt=login`/`max_age`). El segundo factor queda como evolución futura. Issues nuevos 0303 (Identity), 0304 (Approvals) y 0306 (PWA), con notas en 0272, 0287, 0288, 0289 y 0292. Aplicado en [identity.md §15.10](../modules/identity.md#1510-reautenticación-para-aprobar-q117), [approvals.md §6.2](../modules/approvals.md#62-aprobar) y [pwa.md §16.2](../modules/pwa.md#162-bandeja-de-aprobaciones). Planteamiento original: **¿Reautenticación al aprobar?** Por defecto se aplicó que aprobar no pide la contraseña, porque una Sesión `Pwa` robada ya puede hacer directamente lo que aprobaría. Alternativa: pedirla para las sensibles con un flujo nuevo en Identity

**Dónde impacta**: E8 (0272, 0290, 0292, 0303, 0304, 0306, 0311), [approvals.md §12](../modules/approvals.md#12-seguridad), [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)

### Q118

**Resuelta** (2026-11-11, PR #19, decisión del usuario; **cambia lo aplicado**): **clientes OAuth confidenciales**. El superadmin puede registrarlos; el servidor genera el secreto (`dc_cs_…`, 256 bits), lo muestra una vez y OpenIddict lo guarda solo como hash (PBKDF2, comprobado con ctx7); `client_secret_basic` o `client_secret_post`, y PKCE sigue obligatorio. Decisiones del agente: solo `redirect_uri` `https`, tipo inmutable y **rotación sin solape** (sustituye el hash al momento, revoca las Sesiones del cliente y conserva las concesiones), porque OpenIddict guarda un solo secreto por cliente; el usuario **aceptó la rotación sin solape** en la revisión del PR #19 (D3, 2026-11-11), que además saca la rotación al issue 0310 y deja a los confidenciales solo `authorization_code` y `refresh_token`, con consentimiento y concesión. Cambia la decisión local de E1 «sin clientes confidenciales»: notas de cambio en 0032 y 0038 e issues nuevos 0308 (servidor) y 0309 (pantalla con el secreto mostrado una vez); sin ADR, porque ADR-0008 no restringe el tipo de cliente. S2 (0003) y 0299 comprueban el conector de claude.ai. Aplicado en [identity.md §6.8 y §15.9](../modules/identity.md#159-clientes-oauth-confidenciales-q118), [mcp.md §3.5](../modules/mcp.md#35-lo-que-depende-de-s2) y [pwa.md §16.6](../modules/pwa.md#166-clientes-oauth-confidenciales-q118). Planteamiento original: **Clientes OAuth confidenciales para el conector de claude.ai.** El conector pide `client_id` y secreto a mano, con el *callback* `https://claude.ai/api/mcp/auth_callback` y el perfil Internet; E1 solo creaba clientes públicos y por defecto se aplicó comprobar con S2 si el conector funcionaba con el secreto vacío. Los *Client ID Metadata Documents* siguen siendo la otra vía a valorar con S2

**Dónde impacta**: E1 (0032, 0038), E8 (0299, 0308, 0309, 0310), S2 (0003), [mcp.md §3.5](../modules/mcp.md#35-lo-que-depende-de-s2)

### Q119

**Resuelta** (2026-11-15, PR #21, decisión del usuario): se aprueba **`Lib.Net.Http.WebPush`** (MIT) para el cifrado `aes128gcm` y la firma VAPID, solo en `DeviceCloud.Adapters.Notifications.Http`, detrás de `INotificationChannel` y con el `HttpClient` del adaptador inyectado (el `SocketsHttpHandler` con `ConnectCallback`, sin *pooling*, de B1) para conservar la política de destinos; la versión se fija al implementar, comprobando que admite ese `HttpClient` y su licencia. Los vectores de RFC 8291 siguen en la suite. Cambia 0333 y notifications.md §8.4. Planteamiento original: **Biblioteca de Web Push.** El cifrado `aes128gcm` (RFC 8291) y la firma VAPID (RFC 8292) se pueden hacer con primitivas de .NET (`ECDiffieHellman`, HKDF, `AesGcm`, `ECDsa`) o con una biblioteca NuGet (`Lib.Net.Http.WebPush` o `WebPush`); ninguna de las dos está en los ADRs ni en ctx7. **Por defecto (aplicada de forma provisional, conservadora)**: implementación propia sin dependencia nueva, detrás de `INotificationChannel`, probada con los vectores del apéndice A de RFC 8291 y un servicio push falso. Alternativa: aprobar una de las bibliotecas (con su `HttpClient` inyectado para conservar la política de destinos)

**Dónde impacta**: E9 (0333), [notifications.md §8.4](../modules/notifications.md#84-web-push)

### Q120

**Resuelta** (2026-11-14, revisión independiente del PR #20, decisión del usuario U3): se acepta la propuesta aplicada. El *feed* del canal Android usa la Sesión `Device` limitada a su canal. Se deja constancia de que **amplía la lista de rutas de U1 de E6** con las dos rutas del *feed*: «Ampliación de E9» en [authorization.md §15](../modules/authorization.md#15-ampliaciones-de-e6) y [storage.md §13.1](../modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1), nota de cambio en 0217 y criterio en 0334, que amplía la tabla de rutas de su test. Las demás rutas de Notifications responden a una Sesión `Device` con `403 session_kind_not_allowed`, el código de E6. [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) pasa a `Aceptado`. Planteamiento original: **Credencial con la que el plugin Android consulta los avisos del servidor.** Con la app cerrada solo existe la Sesión `Device`, que no tiene la API REST (U1 de E6). **Por defecto (aplicada de forma provisional, conservadora; [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md), `Propuesto`)**: un *feed* propio (`/api/notifications/device-feed` y `ack`) que solo acepta la Sesión `Device` y solo devuelve las entregas del canal Android que el usuario creó para **ese** Dispositivo desde la PWA, con contenido mínimo y rutas de lista cerrada. Alternativas: una credencial nueva solo para avisos; o consultar solo con la app abierta, con la Sesión `Pwa` del WebView

**Dónde impacta**: E9 (0334, 0340, 0341), [notifications.md §9](../modules/notifications.md#9-canal-android), ADR-0033

### Q121

**Resuelta** (2026-11-15, PR #21, decisión del usuario): **solo `https`**, también para los destinos de la lista permitida, tal como estaba aplicada; el punto 2 de ADR-0038 deja de ser provisional en esto. Planteamiento original: **`http` para destinos de la lista permitida.** Un ntfy o un Home Assistant de casa suelen ir sin TLS. **Por defecto (aplicada de forma provisional, conservadora)**: solo `https`, también para las direcciones de la lista permitida (el perfil LAN de ADR-0018 ya usa una CA propia, que se añade al contenedor). Alternativa: permitir `http` solo en entradas de la lista marcadas `allowHttp`, con aviso de que el contenido y la firma viajan sin cifrar por la red de casa

**Dónde impacta**: E9 (0314, 0315), [notifications.md §8.6](../modules/notifications.md#86-destinos-salientes-ssrf), ADR-0038

### Q122

**Resuelta** (2026-11-15, PR #21, decisión del usuario): **lista cerrada** de servicios push en configuración (FCM, Mozilla, Windows y Apple), en 443 y con dirección pública, tal como estaba aplicada; el punto 2 de ADR-0038 deja de ser provisional en esto. Planteamiento original: **Servicios push admitidos.** El *endpoint* de una suscripción Web Push lo elige el navegador y la PWA lo envía, así que es una vía de SSRF. **Por defecto (aplicada de forma provisional, conservadora)**: solo hosts de una lista cerrada de configuración (FCM, Mozilla, Windows y Apple), en 443 y con dirección pública; un navegador con otro servicio push no puede suscribirse. Alternativa: cualquier host `https` público en 443

**Dónde impacta**: E9 (0332), [notifications.md §8.4](../modules/notifications.md#84-web-push)

### Q123

**Resuelta** (2026-11-15, PR #21, decisión del usuario): el admin gestor **no** recibe avisos de sus usuarios ni Espacios asignados; los ve en la PWA. Sin cambios en lo aplicado. Planteamiento original: **¿Avisos para el admin gestor?** El usuario fijó los destinatarios (dueño del Dispositivo, del Espacio, aprobador, superadmin) sin nombrar al admin gestor. **Por defecto (aplicada de forma provisional, conservadora)**: el admin gestor no recibe avisos de los usuarios ni de los Espacios que tiene asignados; los ve en la PWA (cuotas, auditoría). Alternativa: tipo opcional, desactivado por defecto, para la cuota al 100 % de sus Espacios asignados

**Dónde impacta**: E9 (0316), [notifications.md §2.2](../modules/notifications.md#22-destinatarios-por-rol)

### Q124

**Resuelta** (2026-11-15, PR #21, decisión del usuario): la suscripción queda **ligada a la Sesión `Pwa`**, tal como estaba aplicada (se borra al cerrar sesión, al caducar o revocarse la Sesión y tras un restablecimiento). Planteamiento original: **Suscripción Web Push ligada a la Sesión `Pwa`.** **Por defecto (aplicada de forma provisional, conservadora)**: la suscripción se borra al cerrar sesión, al revocarse o caducar la Sesión (30 días deslizantes) y al aceptar un restablecimiento de contraseña; la PWA la vuelve a registrar al iniciar sesión. Así un navegador compartido no sigue recibiendo los avisos de quien ya salió. Consecuencia: quien no abre la PWA en 30 días deja de recibir Web Push. Alternativa: ligarla solo al usuario y borrarla solo al cerrar sesión de forma explícita

**Dónde impacta**: E9 (0332, 0337), [notifications.md §8.4](../modules/notifications.md#84-web-push)

### Q125

**Resuelta** (2026-11-15, PR #21, decisión del usuario): **sin plantilla de Gotify** en el MVP, tal como estaba aplicada. Planteamiento original: **Plantilla de Gotify.** El usuario puso Gotify como ejemplo del JSON genérico, pero Gotify solo acepta su propio formato (`/message` con token de aplicación). **Por defecto (aplicada de forma provisional, conservadora)**: sin plantilla de Gotify en el MVP; se documenta que necesita un intermediario (por ejemplo, Home Assistant). Alternativa: tercera plantilla «Gotify» con el token protegido como el de ntfy

**Dónde impacta**: E9 (0330), [notifications.md §8.5](../modules/notifications.md#85-webhooks)

### Q126

**Resuelta** (2026-11-14, revisión independiente del PR #20, decisión del usuario U2; **cambia lo aplicado**): «Ocultar nombres» viene **activado por defecto** en los webhooks hacia destinos públicos (por ejemplo `ntfy.sh`) y **desactivado** en Web Push, en Android y en los destinos locales de la lista permitida. El usuario lo puede cambiar por canal. Aplicado en [notifications.md §7.2 y §8.5](../modules/notifications.md#72-plantillas-saneado-y-contenido), ADR-0038 (punto 4 bis) y los issues 0329, 0330, 0338 y 0348. Planteamiento original: **Nombres en los webhooks hacia servicios de terceros.** El ejemplo del usuario («Backup del portátil fallido: 3 errores») lleva el nombre del Dispositivo, pero un webhook a `ntfy.sh` lo deja en un servicio público. **Por defecto (aplicada de forma provisional)**: los avisos llevan los nombres del propio usuario (Dispositivo, Espacio, canal) en todos los canales, con la opción «Ocultar nombres» por canal, desactivada por defecto; los avisos del sistema nunca llevan nombres. Alternativa: «Ocultar nombres» activada por defecto en los webhooks

**Dónde impacta**: E9 (0316, 0329, 0338), [notifications.md §7.2](../modules/notifications.md#72-plantillas-saneado-y-contenido)

### Q127

**Resuelta** (2026-11-23, PR #22, decisión del usuario U1; **cambia lo aplicado**): se **excluyen** del volcado los hashes de contraseña (`UserCredential`, todos los `Kind`). Tras reconstruir, el superadmin entra con `identity recover` y emite Invitaciones `PasswordReset` al resto de usuarios. Aplicado en [ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (nuevo en el mismo PR), [identity.md §17](../modules/identity.md#17-ampliaciones-de-e10), [replication.md §8](../modules/replication.md#8-reconstrucción-del-servidor), los issues 0359, 0372 y 0373, la guía de recuperación y el kit. Planteamiento original: **Hashes de contraseña en el volcado del export.** El usuario decidió que en el disco no quede ningún secreto y pidió revisar cada tabla. `UserCredential` guarda el hash Argon2id de cada contraseña: no es una credencial, pero quien robe el disco puede intentar un ataque de diccionario sin conexión (el disco ya lleva todos los ficheros en claro). **Por defecto (aplicada de forma provisional)**: se **incluye**, porque sin ella nadie podría iniciar sesión en el servidor reconstruido y habría que restablecer todas las cuentas con la recuperación fuera de banda (`identity recover`) e Invitaciones. Alternativa conservadora en seguridad: excluirla y que la reconstrucción deje a todos los usuarios con restablecimiento pendiente (paso de reinicio de Identity)

**Dónde impacta**: E10 (0359, 0372, 0373), [ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), [identity.md §17](../modules/identity.md#17-ampliaciones-de-e10)

### Q128

**Resuelta** (2026-11-23, PR #22, decisión del usuario U2; **cambia lo aplicado**): se aplican las **reglas de E8**. Un Destino del servidor de **alcance parcial** se ve y se lanza por MCP si la credencial es de un superadmin y todas sus raíces están en el alcance de la credencial (ADR-0035) y son legibles sin bases privilegiadas; uno de **servidor completo**, nunca. `configure_replication` vale también para Destinos del servidor: se ejecuta al aprobar, en la Sesión `Pwa` del superadmin (ADR-0036), y si añade el volcado exige además la reautenticación `export_dump` (ADR-0037). Aplicado en [replication.md §11](../modules/replication.md#11-mcp-y-aprobaciones), [mcp.md §14](../modules/mcp.md#14-ampliaciones-de-e10), [approvals.md §15](../modules/approvals.md#15-ampliaciones-de-e10) y los issues 0384 y 0385. Planteamiento original: **Destinos del servidor desde MCP.** [ADR-0019](../adr/0019-export-disco-externo.md) prevé el disparo manual «PWA o MCP» y el usuario pidió tools para consultar y lanzar «el export de un disco ya registrado», con las reglas de alcance de E8. Pero los Destinos del servidor (y con ellos el export completo y el volcado) son control del superadmin, que [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md) limita a la Sesión `Pwa`, y ningún alcance de una credencial de IA cubre «servidor completo». **Por defecto (aplicada de forma provisional, conservadora)**: las tools ven, lanzan y (por aprobación) configuran solo Destinos de **Dispositivos PC del dueño** cuyas raíces estén todas en el alcance y sean legibles; los del servidor, solo desde la PWA. Alternativa: dejar consultar y lanzar los Destinos del servidor de alcance parcial a una credencial de IA del superadmin por aprobación (se ejecutaría con su Sesión `Pwa`, ADR-0036)

**Dónde impacta**: E10 (0384, 0385), [mcp.md §14.1](../modules/mcp.md#141-qué-destinos-ve-una-ia), [replication.md §11](../modules/replication.md#11-mcp-y-aprobaciones)

### Q129

**Resuelta** (2026-11-23, PR #23, decisión del usuario): se aprueba **`QRCoder`** (MIT, salida SVG), tal como estaba aplicada; la licencia y la versión se comprueban al fijarla en `Directory.Packages.props` (0405). Planteamiento original: **Biblioteca para el QR del kit de recuperación de la réplica.** El usuario decidió entregar el kit «en texto y QR» (E11), pero ningún ADR recoge una biblioteca de QR y la regla es no añadir dependencias sin preguntar. **Por defecto (aplicada de forma provisional)**: `QRCoder` (MIT, sin dependencias nativas) solo en `DeviceCloud.Replication.Infrastructure`, que genera un SVG que la PWA muestra como imagen; así la PWA no añade paquetes npm y la clave no pasa por más código del navegador que el que la muestra. Alternativas: un paquete npm de QR en la PWA; o entregar solo el texto y dejar el QR para más adelante

**Dónde impacta**: E11 (0405, 0438), [replication-s3.md §6](../modules/replication-s3.md#6-adaptadores-previstos)

### Q130

**Resuelta** (2026-11-23, PR #23, decisión del usuario): **solo `https`**, también para las entradas de la lista permitida de la réplica, tal como estaba aplicada; ADR-0044 lo recoge como decisión del usuario. Planteamiento original: **`http` para un S3 de la red de casa.** ADR-0044 aplica a los endpoints S3 la política de destinos salientes de ADR-0038, que solo admite `https` ([Q121](#q121)). Muchos S3 caseros (un NAS con un motor compatible) van sin TLS. El contenido y los metadatos ya viajan cifrados (ADR-0043) y SigV4 no envía la clave secreta, pero sin TLS se ven los tamaños, los nombres opacos y las cabeceras, y un intermediario puede bloquear o reordenar. **Por defecto (aplicada de forma provisional, conservadora)**: solo `https`, también para las entradas de `Replication:Replica:S3PrivateAllowlist` (con una CA propia añadida al contenedor, como el perfil LAN de ADR-0018). Alternativa: permitir `http` solo en entradas de esa lista marcadas `allowHttp`, con aviso en la PWA

**Dónde impacta**: E11 (0402, 0412), [replication-s3.md §17](../modules/replication-s3.md#17-destinos-salientes)

### Q131

**Resuelta** (2026-11-23, PR #23, decisión del usuario): era una **discrepancia** entre el glosario y la decisión 6 del usuario en E11, que ya decía que solo el superadmin configura la réplica. Queda registrada y resuelta a favor de la decisión del usuario: `admin` sobre un Nodo **no** configura su réplica. Anotado en el glosario junto a `admin` («réplica: solo el superadmin»), sin cambiar nada de lo aplicado. Planteamiento original: **¿La acción `admin` sobre un Nodo configura su réplica?** El glosario define `admin` como «Administrar el nodo (retención, réplica)», pero el usuario decidió en E11 que **solo el superadmin** crea Destinos S3 y sus vínculos. **Por defecto (aplicada de forma provisional, conservadora)**: `admin` sobre un Nodo **no** permite configurar su réplica; solo el superadmin en su Sesión `Pwa` (o por aprobación de `configure_replication` con credenciales de un superadmin). Alternativa: que un usuario con `admin` sobre una carpeta pueda pedir un vínculo de esa carpeta a un Destino S3 existente, con la aprobación de un superadmin

**Dónde impacta**: E11 (0412, 0414), [replication-s3.md §1](../modules/replication-s3.md#1-responsabilidad-y-límites), glosario

### Q132

**Resuelta** (2026-11-23, PR #23, decisión del usuario U3; **cambia lo aplicado**): restaura desde la réplica quien tenga **`restore` + `read`** efectivos sobre el Nodo, con las reglas existentes (destino con `write` y cuota). El Nodo tiene que seguir existiendo en el servidor con esos permisos; para un Nodo **purgado**, la regla conservadora que decide el agente: valen los permisos del antepasado más cercano que sigue existiendo solo si en la cadena purgada no había ACE propias según el manifiesto; si las había, o no queda antepasado, solo el superadmin. El contenido **siempre** se descarga y descifra de la réplica, nunca se reutiliza un Blob local por hash (contra el *confused deputy*). El superadmin explora y restaura con la auditoría `storage.superadmin.access` (ADR-0023, ADR-0025). Aplicado en [ADR-0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md), [replication-s3.md §16](../modules/replication-s3.md#16-restauración), [storage.md §17.3](../modules/storage.md#173-restauración-desde-la-réplica), pwa.md §19 y los issues 0428, 0429 y 0440. Planteamiento original: **¿Quién restaura desde la réplica?** El usuario decidió restaurar Nodos sueltos desde la PWA «con las reglas de autorización y cuota de restauración existentes», y que solo el superadmin gestiona los Destinos S3. Explorar la réplica muestra nombres de Nodos que pueden no existir ya en el servidor, cuya ACL solo está en el manifiesto (informativa). **Por defecto (aplicada de forma provisional, conservadora)**: solo el **superadmin** en su Sesión `Pwa` explora y restaura; el destino exige `write` y la cuota del Espacio y del usuario como cualquier Versión nueva. Alternativa: permitir a un usuario restaurar los Nodos de la réplica sobre los que la ACL del manifiesto le da `restore` (y `read`), a una carpeta suya con `write`

**Dónde impacta**: E11 (0428, 0429, 0440), [replication-s3.md §16](../modules/replication-s3.md#16-restauración), [ADR-0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md)

### Q133

**Resuelta** (2026-11-23, PR #24, decisión del usuario; **cambia lo aplicado**): el anillo de Data Protection se **cifra en reposo con `ProtectKeysWithCertificate`** (`CertificateXmlEncryptor`). El certificado (PFX con clave privada) lo genera la instalación y se monta como secreto, fuera del volumen de PostgreSQL. Protege ante el robo de la base de datos, de su volumen o de un volcado; no ante el robo del host entero con el disco sin cifrar, que sigue siendo riesgo residual con la recomendación de LUKS (ADR-0014). Perder el certificado equivale a regenerar las claves, como tras una restauración de E10. El certificado se puede copiar por separado, pero nunca va en el volcado, en los exports ni en las réplicas. Aplicado en [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) (nuevo; complementa a ADR-0008 y ADR-0042, concreta ADR-0014 y corrige el riesgo que ADR-0043 dejaba como provisional, sin editarlos), [identity.md §9, §17.1 y §19](../modules/identity.md#19-cifrado-del-anillo-en-reposo-q133), [replication.md §7.2](../modules/replication.md#72-cómo) y [replication-s3.md §8, §23, §24 y §26](../modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave), los issues 0022, 0405 y 0443 y los nuevos 0448 (generación en la instalación, secreto del compose, comprobación del anillo al arrancar y rotación), 0449 (certificado perdido) y 0450 (robo de la base de datos y exclusión del certificado). Planteamiento original: **Proteger el anillo de Data Protection en reposo.** El anillo vive en la misma PostgreSQL que los secretos que protege (claves de OpenIddict, secretos de webhooks y VAPID, y desde E11 la clave maestra y las credenciales de la réplica). El volcado lo excluye (ADR-0042), pero quien robe la base de datos entera o el host puede descifrarlo todo, también la clave maestra de la réplica, que da acceso a todo lo replicado (revisión del PR #23). **Por defecto (aplicada de forma provisional, conservadora)**: no se hace nada en E11; se documenta como riesgo residual en ADR-0043 y en replication-s3.md §8 y §24, y se recomienda el cifrado del disco del host (ADR-0014). Alternativas: cifrar el anillo con una clave fuera de la base de datos (fichero o secreto del contenedor, `ProtectKeysWith…`), con su propio procedimiento de copia y recuperación; o pedir una frase de paso al arrancar el servidor

**Dónde impacta**: E1 (0022, 0448), E9, E11 (0405, 0443, 0449, 0450), [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md), [ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), [replication-s3.md §8](../modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave)

### Q135

**Resuelta** (2026-11-24, decisión del usuario D1, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): pasan a `Aceptado` ADR-0002, 0003, 0006, 0007, 0008, 0012, 0013, 0017 y 0018 (solo su línea de estado). [ADR-0047](../adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md) (nuevo, `Aceptado`) complementa a ADR-0012 con lo especificado en E4: pasos idempotentes sin una transacción única, `replan` y el metadato `uploadId` (los cinco de ADR-0012 más `uploadId`). ADR-0005 sigue `Propuesto` hasta el spike S1

**Dónde impacta**: PR 1: ADR-0002, 0003, 0006, 0007, 0008, 0012, 0013, 0017, 0018 y [ADR-0047](../adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md), `docs/README.md`, [ingest.md §12.1](../modules/ingest.md#121-dos-clases-de-subida), [cliente-dotnet.md](../modules/cliente-dotnet.md) e issues 0115, 0190 y 0231

### Q136

**Resuelta** (2026-11-24, decisión del usuario D2, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): regla única para el error de Sesión. **`session_kind_not_allowed`** siempre que una Sesión `Device` llame a una ruta que no admite; **`interactive_session_required`** solo cuando un Token o un `OAuthClient` llama a una ruta que exige Sesión `Pwa`. Se revisa `interactive_session_not_allowed`

**Dónde impacta**: PR 2: [authorization.md §15](../modules/authorization.md), los códigos de error de todos los módulos ([approvals.md §6](../modules/approvals.md), [replication.md](../modules/replication.md), [backup.md](../modules/backup.md), [identity.md](../modules/identity.md), [storage.md](../modules/storage.md), [notifications.md](../modules/notifications.md), [mcp.md](../modules/mcp.md)) y sus escenarios, incluido 0217

### Q137

**Resuelta** (2026-11-24, decisión del usuario D3, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): se mantienen los patrones estrictos del test del catálogo de secretos del volcado; **cada módulo declara sus columnas permitidas**, con justificación por columna, mediante `IDumpExclusionContribution`. [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md) (nuevo, `Aceptado`) complementa a ADR-0042 y corrige su afirmación de que varios módulos no tienen columnas con nombre de secreto

**Dónde impacta**: PR 1: [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md). PR 2: issue 0359 (aportaciones de cada módulo), [replication.md §3.3 y §7.2](../modules/replication.md#72-cómo), [identity.md §17.1](../modules/identity.md#171-tablas-de-identity-en-el-volcado) y los documentos de Storage, Authorization, Backup, Ingest, Approvals, Notifications y Settings

### Q138

**Resuelta** (2026-11-24, decisión del usuario D4, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): el tope de 90 días de Object Lock `COMPLIANCE` se aplica a la **retención total**: con `COMPLIANCE`, `RemoteTrashDays` ≤ 83, de modo que `RemoteTrashDays + 7` ≤ 90 (`RemoteTrashDays + ObjectLockRenewSlack ≤ ComplianceMaxRetentionDays`). Registrado en [ADR-0049](../adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md) (nuevo, `Aceptado`), que complementa a ADR-0044

**Dónde impacta**: PR 1: [ADR-0049](../adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md). PR 4: [replication-s3.md §11](../modules/replication-s3.md#11-papelera-remota-y-object-lock) y su tabla de validación, issues 0399 y 0413

### Q139

**Resuelta** (2026-11-24, decisión del usuario D5, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): tras `restore-from-export --new-instance-id`, **`AdoptDisk` también admite un marcador con el mismo `targetId` y distinto `instanceId`** cuando el Destino está en `server_restored`. Conserva el export y la papelera, y pide confirmación, más la reautenticación `export_dump` si el perfil lleva volcado. Registrado en [ADR-0049](../adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md), que complementa a ADR-0042 (punto 5)

**Dónde impacta**: PR 1: [ADR-0049](../adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md). PR 4 (decisión del usuario): [replication.md §5.2 y §6](../modules/replication.md#52-marcador) e issues 0398, 0361 y 0375

### Q140

**Resuelta** (2026-11-24, decisión del usuario D6, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): «bucket» se sustituye por **«Contenedor del motor»**, que entra en el glosario como el contenedor físico del almacén de Blobs propio. Solo se admite `S3.Bucket` como identificador de configuración del adaptador S3; `checks.md` y los agentes `impl-*` lo aclaran. Las citas en ADR aceptados no se editan

**Dónde impacta**: PR 1: [glosario](01-glosario.md), [storage.md](../modules/storage.md), issue 0047, [03-arquitectura](03-arquitectura-propuesta.md#clave-de-blob-en-el-motor), `docs/prompts/sesion-setup.md`, `.claude/skills/coherence/checks.md` y `.claude/agents/impl-*.md`

### Q141

**Resuelta** (2026-11-24, decisión del usuario D9, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): los 14 y 30 días de E11, el 1 % con mínimo 100 de E10 y los objetivos p95 de [Q56](#q56) son **«decisión del usuario»** en todas partes. «Propuesta local» queda para los rangos admitidos y las cifras que eligió el agente (las 6 h sin progreso, `MaxRunsPerDevicePerDay`, etc.)

**Dónde impacta**: PR 3: [replication.md](../modules/replication.md), [storage.md](../modules/storage.md), [authorization.md](../modules/authorization.md), [roadmap](../roadmap.md), `docs/README.md`, los prompts `implementacion-local-e3.md` y `implementacion-local-e5.md` y los issues de E3, E5, E10 y E11 que citan esas cifras (entre ellos 0094 y 0176)

### Q142

**Resuelta** (2026-11-24, decisión del usuario D10, [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)): un export que termina `Interrupted` **sí se avisa** con `export.run_failed`, como ya decía [notifications.md §17.1](../modules/notifications.md)

**Dónde impacta**: PR 2: [replication.md §12.4](../modules/replication.md#12-eventos-y-auditoría) e issue 0387

### Q143

**Resuelta** (2026-12-23, decisión del usuario, medición de 0176 anotada en [Q56](#q56)):

1. **Listado por ACL**. `ListChildren` de 500 hijos queda al límite (p95 154 y 140 ms frente a 150). De una petición de 94 ms, 60 son la lectura de los ancestros de los 500 hijos, que se hace dos veces para detectar movimientos. Se **optimiza en un issue aparte** ([0451](../../issues/03-autorizacion/0451-leer-una-sola-vez-los-ancestros-de-los-hermanos-al-autorizar-un-listado.md)), sin caché global y sin cambiar el objetivo; E5 se cierra con la cifra documentada y hasta entonces el banco de 0176 puede fallar por ella.
2. **Búsqueda**. Cumple el tiempo (p95 ≤ 211 ms frente a 300), pero con 110 000 Nodos PostgreSQL elige un recorrido secuencial (15 ms) y no `ix_nodes_name_trgm` (5 ms si se fuerza). El criterio pasa a ser que el índice sea **utilizable** por la consulta real, no que se elija a ese volumen.

**Dónde impacta**: ADR-0007, E3 (0451), E5 (0140, 0176)

### Q147

**Resuelta** (2026-12-25, decisión del usuario durante la implementación de E7; las seis propuestas del PM, aprobadas):

1. **Ubicación de las fotos**. Android 10+ entrega las fotos sin su ubicación GPS si la app no tiene `ACCESS_MEDIA_LOCATION`. La app pide ese permiso junto al de medios y lee el original; si se deniega, el origen «Cámara y galería» **no se copia hasta que se conceda**, con un solo aviso claro; los demás orígenes se copian igual (sin el permiso, Android rechaza la lectura del original de cualquier foto o vídeo de otra aplicación, tenga ubicación o no).
2. **Wi-Fi sin internet**. Las copias se hacen también por una red sin salida a internet, porque el servidor está en casa: la condición de red no exige internet validado.
3. **`base-uri 'self'`** en la CSP de la app, en lugar de `'none'`: sin él, recargar una ruta anidada deja la app en blanco.
4. **`androidx.appcompat`** se acepta como dependencia directa de `:app` (Capacitor ya la incluye).
5. **`androidx.work:work-testing`** se acepta solo para tests; no va en el APK.
6. **Carpeta SAF que aparece vacía**. Android muestra igual una carpeta vacía que una que no se puede leer: no se borra nada en el servidor y se avisa. A cambio, vaciar una carpeta sin eliminarla no propaga los borrados.

**Dónde impacta**: ADR-0010, [app-android.md](../modules/app-android.md) §2.5, §3.2, §4.3, §4.5 y §7.2, E7 (0233, 0234, 0241, 0244)

### Q148

**Resuelta** (2026-12-25, decisión del usuario durante la implementación de E7; las tres propuestas del PM, aprobadas):

1. **Matriz de la prueba de extremo a extremo**. La imagen del emulador de API 29 trae WebView 74 y la app exige 119, así que el recorrido completo de 0254 se prueba solo en **API 36**. En API 29 se comprueba el aviso de WebView antiguo y siguen los tests instrumentados; Android 10 se añade a las pruebas manuales.
2. **Desvincular sin Sesión**. «Solo en este móvil» (`unlink({mode: 'local'})`) se permite sin iniciar sesión, con su confirmación nativa: si el servidor anterior ya no existe, es la única forma de cambiar de servidor. «Revincular más tarde» y «Revocar» siguen exigiendo Sesión en la PWA.
3. **Rechazar la confirmación al revincular**. Si el canje era de un Dispositivo que ya existía, rechazarla no lo revoca: queda en `relink_required`, como estaba. En una vinculación nueva se sigue revocando el Dispositivo recién creado.

**Dónde impacta**: [app-android.md](../modules/app-android.md) §8.1, §8.4, §8.5 y §16, [pwa.md](../modules/pwa.md) §15, E7 (0229, 0246, 0247, 0254)

### Q149

**Resuelta** (2026-12-25, decisión del usuario al cerrar E7). Dos criterios de 0256 no se cumplen al pie de la letra y se **aceptan como están**:

1. **`iframe` del mismo origen**. El issue pide que una llamada a `parent.androidBridge` no se despache; Capacitor sí la despacha. Basta con `frame-src 'none'`, que impide incrustar páginas, y con la confirmación nativa de las operaciones delicadas.
2. **`adb backup`**. El almacenamiento del WebView sale en el APK de depuración, porque Android no aplica las reglas de exclusión a las apps depurables. El APK publicado no lo es.

**Dónde impacta**: [app-android.md](../modules/app-android.md) §3.5, §14 y §16, E7 (0256)

### Q152

**Resuelta** (2026-12-30, decisión del usuario; encontrada en la revisión de 0259 y 0262). `GET /api/me/storage` devolvía el id, el nombre, el uso y la cuota de todos los Espacios propios a un Token o a un cliente OAuth limitados a una carpeta. No daba acceso al contenido, pero revelaba que existían carpetas no concedidas.

A una credencial con alcance se le devuelven los totales del usuario y, en `spaces`, solo los Espacios propios que también le daría `GET /api/spaces`, es decir, aquellos cuya raíz puede leer. Una Sesión `Pwa` sigue viéndolos todos. Descartadas: dejarlo como estaba y exigir una Sesión `Pwa`.

**Dónde impacta**: [storage.md](../modules/storage.md) §9, [authorization.md](../modules/authorization.md) §16.1, E2 (0056) y E8
