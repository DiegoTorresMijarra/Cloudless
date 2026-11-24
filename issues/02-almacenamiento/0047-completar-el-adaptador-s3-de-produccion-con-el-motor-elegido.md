---
id: 0047
titulo: Completar el adaptador S3 de producción para el motor elegido en el spike S1
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0005, ADR-0014, ADR-0017]
depende_de: [0002, 0046]
estado: pendiente
---

## Contexto
ADR-0005 prevé un único adaptador `S3BlobStore` con perfiles para SeaweedFS y RustFS. El issue 0001 deja un esqueleto y el issue 0002 decide el motor por defecto. Este issue lo deja listo para producción. **No se empieza hasta que 0002 cierre** (S1 bloquea el adaptador S3 de E2, ver la [hoja de ruta](../../docs/roadmap.md)). Ver [storage.md §4](../../docs/modules/storage.md#4-adaptadores-previstos).

## Alcance
- Configuración (`Storage:BlobStore:S3:*`): endpoint, contenedor del motor (`S3.Bucket`, por defecto `devicecloud-blobs`; no es un Espacio), perfil del motor, credenciales por variables de entorno, path-style.
- Creación del contenedor del motor al arrancar si no existe (configurable).
- Subida multipart para objetos grandes (umbral y tamaño de parte configurables, valores según 0002) y abortado de multiparts incompletos.
- Reintentos con espera exponencial ante errores transitorios; errores no transitorios propagados como excepciones del puerto.
- Comprobación de salud (`/health`) del motor.
- Trazas y métricas (OpenTelemetry si 0011 está hecho; si no, logs estructurados).
- La suite de contrato ampliada en 0046 pasa con el motor elegido (y con el otro perfil, informativa).

## Fuera de alcance
- Servicio del motor en el compose y fijado de la imagen (0012). SSE / cifrado en reposo (decisión de 0002 y ADR-0014).

## Criterios de aceptación
```gherkin
Escenario: la suite de contrato pasa con el motor elegido
  Dado el motor elegido en 0002 arrancado con Testcontainers
  Cuando se ejecuta la suite de contrato de IBlobStore con el adaptador S3
  Entonces todas las pruebas pasan

Escenario: objeto grande en multipart
  Dado un Blob de 2 GB
  Cuando se sube con PutAsync y se lee por rangos
  Entonces el contenido coincide con su hash y no quedan multiparts abiertos

Escenario: error transitorio
  Dado un motor que responde 503 a la primera petición
  Cuando se llama a PutAsync
  Entonces el adaptador reintenta y la operación termina bien

Escenario: credenciales incorrectas
  Dado credenciales S3 inválidas
  Cuando arranca el Host con Provider = S3
  Entonces la comprobación de salud falla con un mensaje que indica el problema de autenticación sin mostrar el secreto

Escenario: spike S1 sin cerrar
  Dado que 0002 no ha decidido el motor
  Cuando se planifica este issue
  Entonces queda bloqueado y E2 sigue con el adaptador FileSystem

# Sin principal: el caso de permiso denegado no aplica a este issue (el motor no es accesible por los clientes, ADR-0012).
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `IBlobStore` contra el motor elegido (obligatoria) y contra el otro perfil (informativa) |
| Integración | Multipart, reintentos y salud con Testcontainers |

## Notas de diseño
- Ninguna dependencia nueva: AWS SDK for .NET ya está previsto en ADR-0005.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
