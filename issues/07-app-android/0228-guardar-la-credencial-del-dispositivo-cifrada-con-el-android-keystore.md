---
id: 0228
titulo: Guardar la credencial del Dispositivo cifrada con una clave del Android Keystore
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0010, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
Decisión del usuario: clave AES en el Android Keystore (en hardware si existe) que cifra la credencial en el almacenamiento privado, excluida de la copia de seguridad y de la transferencia entre dispositivos, sin biometría porque el backup corre con el móvil bloqueado, y persistencia atómica del refresh rotado. Ver [app-android.md §8.2](../../docs/modules/app-android.md#82-almacén-de-la-credencial).

## Alcance
- Adaptador `KeystoreCredentialStore` en `:devicecloud-backup`: clave `devicecloud-credential-v1` AES-256-GCM en `AndroidKeyStore`, sin autenticación de usuario ni desbloqueo exigidos, StrongBox si existe (si falla, TEE); `credential.bin` en `noBackupFilesDir/credential/` con versión de formato, IV y datos asociados fijos.
- Escritura atómica y durable: temporal en la misma carpeta, `fd.sync()`, `rename`, `Os.fsync` de la carpeta.
- Credencial ilegible (clave invalidada o perdida, fichero corrupto, versión de formato desconocida) → `CredentialUnreadable`, sin borrar nada hasta que el motor lo decida (0229).
- Pasa la suite de contrato de `CredentialStore` (0227) en Robolectric y, para el Keystore real, en el emulador.

## Fuera de alcance
- Reglas de exclusión de la copia de seguridad de toda la app (0244). Refresco y vinculación (0229).

## Criterios de aceptación
```gherkin
Escenario: guardar y cargar
  Dado una credencial con refresh token, deviceId y URL del servidor
  Cuando se guarda y se vuelve a cargar tras reiniciar el proceso
  Entonces se obtiene la misma credencial y el fichero no contiene el token en claro

Escenario: funciona con el móvil bloqueado
  Dado el emulador con PIN y la pantalla bloqueada tras el primer desbloqueo
  Cuando un trabajo en segundo plano carga y guarda la credencial
  Entonces ambas operaciones funcionan

Escenario: error, corte a mitad del guardado
  Dado una credencial guardada R1
  Cuando el proceso muere tras escribir el temporal y antes del rename
  Entonces al cargar se obtiene R1 íntegra y el temporal se ignora y se borra

Escenario: error, clave del Keystore perdida
  Dado credential.bin válido y la clave borrada del Keystore
  Cuando se carga
  Entonces lanza CredentialUnreadable sin hacer ninguna petición

Escenario: permiso denegado a otra app
  Dado otra app instalada en el emulador
  Cuando intenta leer /data/data/app.devicecloud.android/no_backup/credential/credential.bin
  Entonces el sistema se lo deniega

Escenario: copia del fichero en otro móvil
  Dado credential.bin copiado a otro emulador con la app instalada
  Cuando la app lo carga
  Entonces lanza CredentialUnreadable
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `CredentialStore` (Robolectric con un Keystore simulado para la lógica de ficheros) |
| Integración (emulador) | Keystore real, pantalla bloqueada, otra app, copia a otro emulador, corte simulado antes del `rename` |

## Notas de diseño
- Sin `machineId` como en E6: la clave no exportable ya ata la credencial al móvil.
- Hasta el primer desbloqueo tras arrancar, el almacenamiento CE no está disponible: la app no es *direct boot aware* y no hace copias.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
