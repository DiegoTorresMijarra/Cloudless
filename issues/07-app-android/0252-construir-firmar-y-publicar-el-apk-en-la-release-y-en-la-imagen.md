---
id: 0252
titulo: Construir el APK, firmarlo con la clave de Android y con minisign y publicarlo en la release y en la imagen
epica: E7 App Android
tipo: chore
tamaño: M
adrs: [ADR-0010, ADR-0031, ADR-0033]
depende_de: [0209, 0221, 0244]
estado: pendiente
---

## Contexto
Decisión del usuario: el APK se firma con la clave de Android del usuario, guardada fuera del repositorio, y también con minisign; el servidor publica el APK de la versión compatible. Mismo mecanismo que los paquetes del PC (0209). Ver [backup.md §16.3](../../docs/modules/backup.md#163-apk-en-la-release-y-en-la-imagen).

## Alcance
- *Job* de release en `ubuntu-latest`: build de la PWA en la configuración `android`, `cap sync`, `assembleRelease` con la versión del tag (`versionName` = SemVer, `versionCode` derivado: `major*10000 + minor*100 + patch`, **propuesta local**).
- Firma con `apksigner` (esquemas v2 y v3) con el *keystore* y sus contraseñas como secretos cifrados de GitHub Actions; sin el secreto, el *job* falla y no se publica nada. `apksigner verify --print-certs` y la huella SHA-256 del certificado al manifiesto (`signingCertificateSha256`).
- Firma minisign del APK con la clave de 0209; `.minisig` publicada.
- Entrada `apk` en `release-manifest.json` (con `androidVersionCode`, `androidMinSdk`, `signingCertificateSha256`) y copia a `/app/agent-packages`; *assets* de la release.
- La huella del certificado queda en la documentación de instalación.
- En los PR, el *job* `android` construye el APK de publicación sin firmar (para detectar roturas) y nunca accede a los secretos.

## Fuera de alcance
- Crear la clave de Android (la crea y custodia el usuario). Google Play.

## Criterios de aceptación
```gherkin
Escenario: release con APK
  Dado un tag v1.1.0 con la CI en verde y los secretos configurados
  Cuando se ejecuta el workflow de release
  Entonces la release y la imagen contienen el APK, su .minisig y la entrada del manifiesto, apksigner verify da la huella de la documentación y minisign -Vm lo verifica

Escenario: error, falta la clave de Android
  Dado un tag sin el secreto del keystore
  Cuando se ejecuta el workflow de release
  Entonces el job de firma falla con un mensaje claro y no se publica ni la imagen ni la release

Escenario: el servidor publica el APK
  Dado la imagen v1.1.0 arrancada
  Cuando se pide GET /api/agent-releases con una Sesión Pwa
  Entonces aparece el apk con el mismo sha256 y signingCertificateSha256 que el manifiesto

Escenario: permiso denegado a los secretos en los PR
  Dado un PR desde una rama
  Cuando se ejecuta el job android
  Entonces construye el APK sin firmar y no tiene acceso a los secretos de firma

Escenario: error, versionCode no creciente
  Dado un tag con una versión menor que la anterior publicada
  Cuando se calcula el versionCode
  Entonces el job falla antes de firmar
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| CI | `actionlint`; build de publicación sin firmar en los PR; prueba de humo de la imagen con el catálogo |
| Manual | Release de prueba con un tag de prerelease en un *fork* con una clave de pruebas |

## Notas de diseño
- Mecanismo con secretos de GitHub Actions: decisión del agente, como en 0209; alternativa documentada: firmar en local y subir el APK firmado antes de publicar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
