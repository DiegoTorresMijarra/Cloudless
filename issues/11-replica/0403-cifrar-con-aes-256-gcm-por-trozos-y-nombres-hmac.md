---
id: 0403
titulo: Implementar IContentCipher con AES-256-GCM por trozos, claves derivadas y nombres de objeto con HMAC
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0014, ADR-0043, ADR-0017]
depende_de: [0399]
estado: pendiente
---

## Contexto
Decisión del usuario: cifrado obligatorio de toda réplica a la nube con AES-256-GCM por Blob y claves derivadas de una clave maestra aleatoria del Destino; también los nombres, las rutas y los metadatos. Formato en [ADR-0043](../../docs/adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) y [replication-s3.md §8](../../docs/modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave).

## Alcance
- Puerto `IContentCipher` en `Replication.Application`; adaptador `AesGcmContentCipher` en `Replication.Infrastructure` con `System.Security.Cryptography` (`AesGcm`, `HKDF`, `HMACSHA256`), sin paquetes nuevos.
- Formato de objeto v1 con la **disposición byte a byte** de [replication-s3.md §8](../../docs/modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave): cabecera de 43 bytes (`DCRE`, versión, tipo, `KeyId` *big-endian*, log2 del tamaño de trozo, sal de 32 bytes), trozos de 1 MiB con etiqueta de 16 bytes, nonce = número de trozo (8 bytes) ‖ marca de último ‖ tres ceros, datos adicionales = cabecera + nombre del objeto.
- Validación **antes de reservar memoria**: versión, tipo y tamaño de trozo admitidos (solo `20` en la versión 1); cualquier otro → `unsupported_cipher_format` sin leer más.
- El número de trozos queda autenticado por la marca de último trozo; **cualquier byte después** del último trozo es un error (`trailing_data`); un objeto sin ningún trozo marcado como último es truncado.
- Tamaño cifrado exacto = 43 + tamaño en claro + 16 × max(1, ⌈tamaño / 1 MiB⌉), comprobado en las pruebas.
- Flujos de cifrado y descifrado en *streaming* (sin cargar el objeto en memoria), con arranque en un trozo dado y sal dada (reanudación multiparte) y cálculo del tamaño cifrado a partir del tamaño en claro.
- Derivación de claves (`content/<tipo>`, `names`, `keycheck`), `BlobObjectName` (`b/<hh>/<hmac>`) y `ComputeKeyCheck`.
- Al descifrar un Blob, comprobación del SHA-256 esperado al final del flujo.
- Borrado de las claves derivadas de la memoria al cerrar los flujos (`CryptographicOperations.ZeroMemory`).

## Fuera de alcance
- Generación y custodia de la clave maestra (0405).

## Criterios de aceptación
```gherkin
Escenario: ida y vuelta
  Dado ficheros de 0 bytes, 1 byte, 1 MiB exacto, 1 MiB + 1 y 3 GiB
  Cuando se cifran y se descifran en flujo
  Entonces el contenido es idéntico y la memoria no crece con el tamaño

Escenario: trozo alterado
  Dado un objeto cifrado con un bit cambiado en el trozo 3
  Cuando se descifra
  Entonces falla con un error de autenticación antes de entregar el trozo 3

Escenario: truncado
  Dado un objeto cifrado sin su último trozo
  Cuando se descifra
  Entonces falla (falta la marca de último trozo)

Escenario: datos sobrantes
  Dado un objeto cifrado con 10 bytes añadidos después de su último trozo
  Cuando se descifra
  Entonces falla con trailing_data

Escenario: tamaño de trozo no admitido
  Dado una cabecera que declara trozos de 2^30 bytes
  Cuando se abre para descifrar
  Entonces falla con unsupported_cipher_format sin reservar memoria para el trozo

Escenario: objeto vacío
  Cuando se cifra un contenido de 0 bytes
  Entonces el objeto mide 59 bytes y se descifra a 0 bytes

Escenario: objeto cambiado de nombre
  Dado el objeto del Blob A guardado con el nombre del Blob B
  Cuando se descifra como B
  Entonces falla la autenticación

Escenario: clave errónea
  Cuando se descifra con otra clave maestra
  Entonces falla la autenticación del primer trozo

Escenario: hash distinto
  Dado un Blob cuyo contenido descifrado no tiene el SHA-256 esperado
  Cuando se lee hasta el final
  Entonces la última lectura falla con blob_hash_mismatch

Escenario: nombres estables y opacos
  Dado el mismo hash y la misma clave maestra
  Cuando se calcula BlobObjectName dos veces
  Entonces da el mismo nombre, que no contiene el hash ni un prefijo suyo

Escenario: reanudación
  Dado un objeto de 40 MiB cifrado con la sal S
  Cuando se cifra de nuevo desde el trozo 16 con la sal S
  Entonces los bytes coinciden con los del cifrado completo desde ese trozo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Vectores fijos del formato (para detectar cambios accidentales), propiedades (ida y vuelta, cualquier alteración falla), reanudación, tamaño cifrado |

## Notas de diseño
- Cifras: trozo de 1 MiB (**propuesta local**). La cabecera permite cambiarlo sin cambiar de versión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
