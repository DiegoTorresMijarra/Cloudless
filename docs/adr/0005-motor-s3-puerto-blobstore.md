# ADR-0005: Motor S3 detrás del puerto IBlobStore; SeaweedFS vs RustFS por spike

- Estado: Propuesto (pendiente de spike)
- Fecha: 2026-11-04

## Contexto y problema
Se quiere reutilizar un almacenamiento compatible con S3 en lugar de escribirlo. MinIO community está archivado desde abril de 2026. Con [ADR-0004](0004-versionado-en-dominio-cas.md) el motor solo necesita operaciones básicas.

## Opciones consideradas
- SeaweedFS (Apache 2.0, maduro, más piezas).
- RustFS (Apache 2.0, 1.0 GA en septiembre de 2026, binario único, consola, más joven).
- Garage (sin versionado; viable con ADR-0004 como alternativa).
- Ceph RGW (descartado por peso).
- Sistema de ficheros local (adaptador de tests / despliegue mínimo).

## Decisión
1. Definir el puerto:
   ```csharp
   interface IBlobStore {
     Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct);
     Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct);
     Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct);
     Task DeleteAsync(BlobHash hash, CancellationToken ct);
     IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct); // para auditoría/GC
   }
   ```
2. Un único adaptador `S3BlobStore` (AWS SDK for .NET, path-style) con perfiles para SeaweedFS y RustFS, más un `FileSystemBlobStore`.
3. **Spike** comparativo con la suite de contrato del puerto y estos criterios: RAM/CPU en reposo y bajo carga, throughput de subida de ficheros grandes y de muchos pequeños, integridad tras corte de energía simulado, facilidad de operación en Docker (arranque, actualización, backup de su metadata), y SSE si se usa para el cifrado en reposo.
4. El resultado del spike actualiza este ADR a `Aceptado` con el motor por defecto.

## Consecuencias
- Positivas: decisión basada en datos; cambiar de motor es cambiar configuración.
- Negativas: el spike retrasa la elección; hay que mantener el adaptador compatible con dos motores al menos hasta decidir.
