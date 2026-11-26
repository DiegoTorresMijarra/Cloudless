# Tests de contrato

Suites abstractas por puerto (`IBlobStore`, `IReplicationTarget`, `IImportSource`, `IIdentityProvider`, ver ADR-0017). Cada adaptador hereda de la suite y la pasa. El proyecto es `DeviceCloud.Contract.Tests` (xUnit).

## IBlobStore (spike S1, issue 0001)

- `IBlobStoreContractTests`: la suite abstracta. Un adaptador solo implementa `CreateStoreAsync()` (un almacén vacío y aislado).
- `FileSystemBlobStoreContractTests`: adaptador de referencia, sin Docker.
- `SeaweedFsBlobStoreContractTests` y `RustFsBlobStoreContractTests`: el adaptador S3 contra cada motor, arrancado con Testcontainers (imágenes de `deploy/docker-compose.yml`). Necesitan Docker. Se pueden ejecutar por motor: `dotnet test tests/Contracts --filter "Engine=rustfs"`.
- Tamaño del Blob grande: 256 MiB por defecto; `DEVICECLOUD_CONTRACT_LARGE_BYTES=4294967296` lo sube a varios GB.
- Diagnóstico: `DEVICECLOUD_ENGINE_LOG_DIR=/ruta` conserva el log de cada contenedor del motor.

`Engines/` y `Support/` también los enlaza el harness de medida `spikes/s1-blobstore/`.
