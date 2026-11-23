# ADR-0014: Cifrado en reposo + réplica cifrada; E2E como evolución

- Estado: Sustituido parcialmente por [ADR-0043](0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (E11, 2026-11-23: el cifrado de la réplica pasa de opcional a obligatorio; el resto sigue vigente)
- Fecha: 2026-11-04

## Contexto y problema
Hay que proteger los datos ante el robo del portátil o de un disco externo y ante el proveedor de nube, sin perder previews, búsqueda, MCP ni el control del superadmin.

## Opciones consideradas
1. Cifrado solo en la réplica externa.
2. **Cifrado en reposo en el servidor + cifrado opcional en réplica y export.**
3. E2E en el cliente.

## Decisión
Opción 2:
- **En reposo**: cifrado de disco del host (LUKS en Linux) como recomendación de despliegue y/o SSE del motor (según el spike de [ADR-0005](0005-motor-s3-puerto-blobstore.md)).
- **Réplica y export**: puerto `IContentCipher` aplicado por destino (AES-256-GCM por blob, claves derivadas de una clave maestra del destino). La clave se guarda protegida en el servidor y se exporta como **kit de recuperación** que el superadmin debe custodiar.
- El export legible a disco ([ADR-0019](0019-export-disco-externo.md)) es en claro por defecto (para abrirlo sin la app); se recomienda cifrado de volumen (BitLocker/VeraCrypt/LUKS) o un modo cifrado opcional.
- **E2E por carpeta**: queda fuera del MVP; se reserva en el modelo (`Blob.EncryptionInfo`) y en el puerto.

## Consecuencias
- Positivas: equilibrio entre seguridad y funcionalidad; cifrado intercambiable.
- Negativas: gestión de claves y riesgo de pérdida de la clave (mitigado con el kit de recuperación).
