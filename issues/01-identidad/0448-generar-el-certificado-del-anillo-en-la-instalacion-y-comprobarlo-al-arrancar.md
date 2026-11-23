---
id: 0448
titulo: Generar el certificado del anillo en la instalación, montarlo como secreto y comprobar el anillo entero al arrancar
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0046, ADR-0008, ADR-0014, ADR-0018]
depende_de: [0012, 0022, 0040]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q133](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-23): el anillo de Data Protection se cifra en reposo con `ProtectKeysWithCertificate`, con un certificado que genera la instalación y que se monta como secreto fuera del volumen de PostgreSQL. 0022 cifra el anillo y no arranca sin certificado. Este issue añade cuatro cosas:
- la generación del certificado en la instalación;
- su montaje en el compose;
- la comprobación de que **cada** clave del anillo se descifra con un certificado montado, para que un certificado equivocado nunca provoque una regeneración silenciosa;
- la rotación con certificados anteriores.

Ver [ADR-0046](../../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) e [identity.md §19](../../docs/modules/identity.md#19-cifrado-del-anillo-en-reposo-q133).

**Orden**: tiene número mayor que el resto de E1 porque se añadió al resolver Q133, después de especificar E11. Ningún issue de E1 depende de él. Hasta que exista, los tests y el desarrollo usan el certificado efímero de 0022.

## Alcance
- **Comando** `devicecloud-server keyring create-certificate --out <ruta>`, con el modo de línea de órdenes del Host de 0040 (sin servidor HTTP):
  - crea el PFX con `CertificateRequest`: RSA de 3072 bits, `CN=DeviceCloud Data Protection`, `KeyEncipherment`, 100 años de validez y sin contraseña;
  - se niega a sobrescribir (`certificate_exists`, código distinto de 0);
  - escribe el fichero con permisos `0400`;
  - imprime en la salida estándar la huella SHA-1 y la SHA-256 del fichero y la recomendación de guardar una copia fuera del servidor (gestor de contraseñas o soporte cifrado, nunca junto a los discos de export ni en la nube de la réplica).
- **Script de instalación** `deploy/init-secrets.sh`:
  - crea `deploy/secrets/` y ejecuta el comando con la imagen del servidor (`docker run --rm`, con el usuario no root de 0012 y `deploy/secrets/` montado en `/out`) para dejar `deploy/secrets/dataprotection.pfx`;
  - si el fichero ya existe, no hace nada y lo dice;
  - `deploy/secrets/` va en `.gitignore`.
- **Compose** (sobre 0012):
  - secreto `dataprotection_cert` (`file: ./secrets/dataprotection.pfx`) montado de solo lectura en `/run/secrets/dataprotection_cert`, fuera del volumen `postgres-data`;
  - bloque comentado para un secreto `dataprotection_cert_previous_1` y su ruta en `DataProtection__PreviousCertificatePaths__0`;
  - `deploy/.env.example` con las variables.
- **Certificados anteriores**: `DataProtection:PreviousCertificatePaths` se añade a `UnprotectKeysWithAnyCertificate`; cada uno se valida como el actual (`certificate_missing`, `certificate_invalid`).
- **Comprobación del anillo al arrancar**, después de la de 0022 y antes de arrancar los servicios alojados y de cualquier uso de Data Protection:
  - lee las filas del anillo, y si alguna clave no lleva `encryptedSecret` de `CertificateXmlEncryptor`, falla con `key_ring_unencrypted_key`;
  - si la huella de alguna clave no está entre los certificados montados, o su descriptor no se descifra, falla con `key_ring_certificate_mismatch`, con las huellas esperadas y las montadas;
  - si el anillo está vacío y hay claves de OpenIddict guardadas, falla con `key_ring_missing`.

  En todos los casos el Host no arranca, termina con código distinto de 0, el anillo no cambia y el mensaje remite a `deploy/README.md`.
- **Log al arrancar** (no auditoría): huella y caducidad del actual, y aviso por cada anterior que ya no usa ninguna clave.
- **`deploy/README.md`**, sección «Certificado del anillo»:
  - instalación con `init-secrets.sh` antes del primer `up`;
  - copia separada y dónde no guardarla;
  - qué protege y el riesgo residual del host sin cifrar (LUKS, ADR-0014);
  - caducidad sin efecto;
  - rotación paso a paso;
  - qué hacer si el Host no arranca por el certificado. La parte de «certificado perdido» la completa 0449; aquí queda el enlace.

## Fuera de alcance
- El cifrado del anillo y el fallo por certificado ausente (0022).
- La regeneración de claves tras perder el certificado (0449).
- Las pruebas de robo de la base de datos y de que el certificado no se exporta (0450).
- Recifrar el anillo con un certificado nuevo para retirar el anterior (fuera del MVP, ADR-0046, punto 7).
- Generar el certificado desde el asistente de primer arranque, que llega demasiado tarde (ADR-0046, opciones).

## Criterios de aceptación
```gherkin
Escenario: generar el certificado en la instalación
  Dado deploy/secrets vacío
  Cuando se ejecuta deploy/init-secrets.sh
  Entonces existe deploy/secrets/dataprotection.pfx con clave privada RSA de 3072 bits, la salida muestra sus huellas y docker compose up arranca el servidor con él

Escenario: no sobrescribir
  Dado un dataprotection.pfx ya generado
  Cuando se ejecuta keyring create-certificate con la misma ruta
  Entonces termina con certificate_exists y el fichero no cambia

Escenario: certificado equivocado
  Dado un anillo cifrado con el certificado A
  Cuando arranca el Host con el certificado B montado como actual y sin anteriores
  Entonces no arranca, el mensaje dice key_ring_certificate_mismatch con la huella de A y la de B, y las filas del anillo son las mismas que antes

Escenario: nunca regenerar en silencio
  Dado un anillo cifrado con el certificado A y el Host arrancado con B
  Cuando el Host termina por key_ring_certificate_mismatch
  Entonces no se ha creado ninguna clave nueva ni se han regenerado las claves de OpenIddict

Escenario: clave en claro en el anillo
  Dado un anillo con una clave insertada sin cifrar
  Cuando arranca el Host
  Entonces no arranca y el mensaje dice key_ring_unencrypted_key

Escenario: anillo vacío en una instalación existente
  Dado claves de OpenIddict guardadas y el anillo vaciado
  Cuando arranca el Host
  Entonces no arranca y el mensaje dice key_ring_missing

Escenario: certificado caducado
  Dado un anillo cifrado con un certificado cuya fecha de caducidad ya ha pasado
  Cuando arranca el Host con ese certificado
  Entonces descifra el anillo, arranca y protege y desprotege datos nuevos

Escenario: rotación
  Dado un anillo cifrado con A
  Cuando arranca con B como actual y A como anterior y se crea una clave nueva
  Entonces las claves antiguas se descifran con A, la nueva va cifrada con B y los secretos protegidos antes se leen igual

Escenario: anterior que falta
  Dado DataProtection:PreviousCertificatePaths con una ruta que no existe
  Cuando arranca el Host
  Entonces no arranca y el mensaje dice certificate_missing con esa ruta

Escenario: certificado fuera del volumen de PostgreSQL
  Dado el compose de deploy/
  Cuando se ejecuta docker compose config
  Entonces el servicio del servidor monta el secreto dataprotection_cert de solo lectura y ningún volumen de postgres contiene la ruta de deploy/secrets

Escenario: permiso denegado, el servidor no puede escribir el secreto
  Dado el servidor en marcha con el usuario no root de 0012
  Cuando el proceso intenta escribir o borrar /run/secrets/dataprotection_cert
  Entonces la operación falla por sistema de ficheros de solo lectura y el certificado no cambia

Escenario: permiso denegado, sin vía remota
  Dado un superadmin con Sesión Pwa
  Cuando busca en la API una ruta para generar, leer o descargar el certificado
  Entonces no existe ninguna: el certificado solo lo maneja quien administra el host
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Generación del certificado (algoritmo, tamaño, uso, validez, clave privada) y negativa a sobrescribir |
| Integración | Host con PostgreSQL (Testcontainers): certificado equivocado, clave en claro, anillo vacío con claves de OpenIddict, caducado, rotación, anterior ausente; en los fallos, filas del anillo y de OpenIddict sin cambios |
| Arquitectura | Solo el adaptador `DeviceCloud.Adapters.Identity.OpenIddict` y el modo de línea de órdenes del Host usan `ProtectKeysWithCertificate`, `UnprotectKeysWithAnyCertificate` y `X509CertificateLoader`; ninguna ruta de la API (lista de endpoints del Host) llega al comando `keyring` |
| CI | `docker compose config` con el secreto; `init-secrets.sh` en el job de humo de 0012; escritura en `/run/secrets` rechazada dentro del contenedor |

## Notas de diseño
- Para comprobar el anillo se leen los XML de las filas (`encryptedSecret`, `decryptorType` y la huella de `X509Data`) y se fuerza el descriptor de cada `IKey` de `IKeyManager.GetAllKeys()`. Data Protection, si una clave no se descifra, la descarta y crea otra al primer uso: por eso la comprobación va antes de cualquier uso **(decisión local)**.
- PFX sin contraseña con permisos `0400` y propietario el usuario del contenedor; el script ajusta el propietario si hace falta **(decisión local, reversible)**.
- El comando se ejecuta con `docker run` y no con `docker compose run`, porque el servicio del compose declara un secreto que todavía no existe **(decisión local)**.
- El certificado de un servidor reconstruido desde un export o desde la réplica es nuevo: la guía de recuperación lo genera en la instalación, como en un servidor nuevo (ADR-0046, punto 9).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
