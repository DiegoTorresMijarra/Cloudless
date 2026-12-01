# Tests de contrato

Suites abstractas por puerto (`IBlobStore`, `IReplicationTarget`, `IImportSource`, `IIdentityProvider`, ver ADR-0017). Cada adaptador hereda de la suite y la pasa. El proyecto es `DeviceCloud.Contract.Tests` (xUnit).

## IBlobStore (spike S1, issue 0001)

- `IBlobStoreContractTests`: la suite abstracta. Un adaptador solo implementa `CreateStoreAsync()` (un almacén vacío y aislado).
- `FileSystemBlobStoreContractTests`: adaptador de referencia, sin Docker.
- `SeaweedFsBlobStoreContractTests` y `RustFsBlobStoreContractTests`: el adaptador S3 contra cada motor, arrancado con Testcontainers (imágenes de `deploy/docker-compose.yml`). Necesitan Docker. Se pueden ejecutar por motor: `dotnet test tests/Contracts --filter "Engine=rustfs"`.
- Tamaño del Blob grande: 256 MiB por defecto; `DEVICECLOUD_CONTRACT_LARGE_BYTES=4294967296` lo sube a varios GB.
- Diagnóstico: `DEVICECLOUD_ENGINE_LOG_DIR=/ruta` conserva el log de cada contenedor del motor.

## IIdentityProvider (issue 0034)

- `Identity/IdentityProviderContractTests`: la suite abstracta, con las dos caras del puerto: las operaciones de salida (listar y revocar Sesiones; los clientes OAuth, escritos y omitidos con `Skip` hasta el issue 0032) y el comportamiento observable de los flujos (PKCE `S256`, `redirect_uri` exacta, código de un solo uso, rotación, reutilización, gracia solo para `Device` con una sola cadena viva, canjes concurrentes, duraciones, grant de vinculación y decisiones de la aplicación). Un adaptador solo implementa `CreateHarnessAsync(settings)`.
- `Identity/IIdentityProviderTestHarness`: lo que da cada adaptador: su servidor arrancado con los ajustes de la suite, `FakeIdentityGrantService` en lugar de la aplicación (concede por defecto, registra los avisos y admite una barrera en `ValidateSessionAsync`), un `ManualClock` y un recurso protegido que responde 200 o 401.
- `Identity/OpenIddictIdentityProviderContractTests`: el adaptador OpenIddict con el Host real contra PostgreSQL (Testcontainers, `postgres:17-alpine`, una base de datos por caso). Necesita Docker.
- `NonCompliantIdentityProviderTests`: un servidor OpenIddict sin rotación de refresh tokens debe fallar el caso de rotación con un mensaje que lo identifica.

`Engines/` y `Support/` también los enlaza el harness de medida `spikes/s1-blobstore/`.
