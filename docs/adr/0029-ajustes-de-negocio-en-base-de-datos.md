# ADR-0029: Ajustes de negocio en base de datos, editables desde la PWA

- Estado: Aceptado
- Fecha: 2026-11-07
- Complementa a [ADR-0022](0022-once-modulos-con-notifications-y-settings.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0022](0022-once-modulos-con-notifications-y-settings.md) crea el módulo **Settings** (`DeviceCloud.Settings.*`) y deja dicho que, mientras no tenga épica, cada módulo lee sus ajustes de la configuración con su propio puerto (`IIdentitySettings`, `IStorageSettings`, `IAuthorizationSettings`, y en E4 `IBackupSettings` e `IIngestSettings`), y que la edición desde la PWA se especifica en E5 ([Q17](../research/04-handoff-especificador.md#preguntas-abiertas)). Hoy todos los ajustes vienen de variables de entorno y se validan al arrancar; cambiar uno exige reiniciar el contenedor.

El usuario decidió en la entrevista de E5 (2026-11-07) cómo se editan. Como cambia la forma de leer los ajustes acordada en Q17, se registra en este ADR.

## Opciones consideradas
- **A.** Mantener todo en variables de entorno y mostrar los valores en la PWA solo para consulta.
- **B. Ajustes de negocio en la base de datos**, editables desde la PWA por el superadmin; la variable de entorno solo **siembra** el valor inicial. La infraestructura sigue siendo solo de entorno.
- **C.** Todo en la base de datos, también la infraestructura.

## Decisión
**Opción B.**
- **Dos clases de ajustes**:
  - **Ajustes de negocio**: cuotas por defecto, papelera, retención y versionado por defecto, umbrales de borrado masivo, política de bloqueo, límites de tus y de la descarga en ZIP, entre otros. Se guardan en el esquema `settings` y se editan desde la PWA. El catálogo exacto está en [settings.md §2](../modules/settings.md#2-catálogo-de-ajustes) y es una propuesta pendiente de confirmación ([Q91](../research/04-handoff-especificador.md#preguntas-abiertas)).
  - **Infraestructura**: base de datos, motor de Blobs, proxy y `ForwardedHeaders`, rutas de disco, claves, URLs públicas. Solo por entorno o configuración, como hasta ahora.
- **Siembra**: al arrancar, un ajuste de negocio sin fila en la base de datos se crea con el valor de su variable de entorno o, si no hay, con su valor por defecto. **Una vez editado desde la PWA, manda la base de datos.** Si al arrancar una variable de entorno difiere del valor guardado, el Host lo avisa en el log y sigue con el de la base de datos.
- **Origen visible**: la PWA muestra de dónde viene cada valor: por defecto, sembrado desde el entorno o editado (con quién y cuándo).
- **Edición**: solo el `superadmin` en una Sesión `Pwa`. Cada ajuste tiene su validación (tipo, rango y reglas entre ajustes); la edición usa concurrencia optimista (`If-Match`) y se audita con el valor anterior y el nuevo.
- **Lectura**: los módulos siguen leyendo con su puerto (`IStorageSettings.Current`…); su adaptador combina los ajustes de negocio, que pide a Settings por su fachada pública, con los de infraestructura, que lee de la configuración. Un cambio se aplica a las operaciones que empiezan después, sin reiniciar.
- La **administración** de cada área (usuarios, Espacios, cuotas de un Espacio o de un usuario, ACL) sigue en su módulo, como decía ADR-0022: Settings solo guarda valores globales y por defecto.

## Consecuencias
- Positivas:
  - El superadmin ajusta la instancia desde el móvil sin tocar el `docker-compose.yml` ni reiniciar.
  - Un fallo de configuración de negocio no impide arrancar: el valor se valida al guardarlo.
  - La auditoría muestra quién cambió cada valor y cuál tenía antes.
- Negativas:
  - Dos fuentes para un mismo ajuste (entorno y base de datos) pueden confundir; se mitiga con el aviso al arrancar y el origen visible en la PWA.
  - Un dump de la base de datos (E10) lleva también los ajustes de negocio.
  - Cada módulo cambia el adaptador de su puerto de ajustes para leer de Settings.
- **Punto pendiente**: el catálogo exacto es una propuesta del agente ([Q91](../research/04-handoff-especificador.md#preguntas-abiertas)); el usuario ya excluyó la retención de la auditoría (D1, 2026-11-07, revisión del PR #12). El ADR está `Aceptado` porque su decisión (dos clases de ajustes, la base de datos manda una vez editado, solo el superadmin en `Pwa`) es del usuario. El catálogo vive en [settings.md §2](../modules/settings.md#2-catálogo-de-ajustes) y no en este ADR, así que añadir o quitar un ajuste no lo sustituye; si el usuario cambiara la decisión en sí, se registraría en un ADR nuevo.
- Implementación: [settings.md](../modules/settings.md) e issues [0136](../../issues/05-pwa/0136-modelar-y-persistir-los-ajustes-de-negocio-con-siembra-desde-el-entorno.md), [0137](../../issues/05-pwa/0137-consultar-y-editar-los-ajustes-de-negocio-desde-la-api.md), [0138](../../issues/05-pwa/0138-leer-desde-settings-los-ajustes-de-negocio-de-los-modulos.md) y [0167](../../issues/05-pwa/0167-editar-los-ajustes-de-negocio-desde-la-pwa.md).
