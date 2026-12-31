# Pruebas manuales pendientes (E0–E8)

Lo que la CI no puede comprobar y necesita tus equipos. Está agrupado por aparato, para hacerlo por tandas. Marca cada casilla y anota lo que veas; con eso basta para cerrar los issues.

| Tanda | Necesitas | Desbloquea |
|---|---|---|
| [0. Preparación](#0-preparación) | PC con Docker | Todo lo demás |
| [1. Móvil: uso diario](#1-móvil-uso-diario) | Tu Android | - |
| [2. Móvil: copia grande y una noche](#2-móvil-copia-grande-y-una-noche-spike-0006) | Android 15 o posterior, cable USB | 0006 → 0258, 0257 y 0132 |
| [3. Navegador](#3-navegador) | Portátil, varios navegadores | - |
| [4. Agente en Windows](#4-agente-en-windows) | Windows, dos memorias USB | - |
| [5. Agente en Linux](#5-agente-en-linux) | Linux con escritorio | - |
| [6. Medidas en el portátil servidor](#6-medidas-en-el-portátil-servidor) | Portátil servidor, .NET 10, 2–3 fotos HEIC | 0066 |
| [7. Publicar en un fork](#7-publicar-en-un-fork) | Un fork en GitHub | 0013 y la primera publicación |
| [8. Clientes de IA](#8-clientes-de-ia) | Dos programas con MCP (p. ej. Claude Code y VS Code) | 0299, y da por hecho el spike S2 |

**Si solo haces una, que sea la 2**: es la que más issues tiene parados. Las tandas 1, 3, 4 y 5 usan el servidor de la 0.

Usa datos de prueba, no tus fotos ni documentos únicos. Si algo falla, apunta la hora, el modelo y una captura; no pegues contraseñas, códigos ni claves.

## 0. Preparación

Levanta el servidor con el Docker del proyecto, como explica [deploy/README.md](../../deploy/README.md). Desde otro equipo o desde el móvil hace falta HTTPS, así que usa el perfil `proxy`. `<IP>` es la de tu PC en la red local.

1. Copia `deploy/.env.example` a `deploy/.env`, cambia las contraseñas y pon estos valores:
   ```bash
   DOMAIN=<IP>
   PUBLIC_URL=https://<IP>
   NETWORK_FORWARDED_HEADERS_ENABLED=true
   ```
   Al entrar por IP en vez de por nombre, Caddy necesita además la línea `default_sni {$DOMAIN}` dentro del primer bloque `{ … }` de `deploy/Caddyfile`. Es un cambio solo para las pruebas: no lo subas. Después, desde `deploy/`:
   ```bash
   ./init-secrets.sh                                                  # solo la primera vez
   docker compose --profile rustfs --profile proxy up -d --build
   docker compose logs devicecloud-server | grep -A1 "Installation code"
   docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt device-cloud-ca.crt
   ```
   Abre los puertos 80 y 443 en el cortafuegos solo para tu red.
2. Instala el certificado `device-cloud-ca.crt` que acabas de copiar:
   - **Android**: pásalo al móvil y ve a *Ajustes → Seguridad → Más ajustes → Cifrado y credenciales → Instalar un certificado → Certificado CA* (los nombres cambian según la marca).
   - **Portátil**: en el almacén del sistema o del navegador. Firefox: *Ajustes → Privacidad → Certificados → Autoridades → Importar*.
3. Abre `https://<IP>/setup` y crea el superadmin con el código. En *Administración → Usuarios* crea una cuenta `admin` y otra `user`.
4. Consigue los programas de prueba:
   - **Agente**: en la última ejecución de la CI de `master`, artefactos `windows-msi-test-build` y `agent-linux-test-build`.
   - **App**: `devicecloud-android-PRUEBAS.apk`, si te la ha pasado el agente. Si no, [fírmala tú](#firmar-la-app-de-pruebas).

**Al acabar todo**, quita el certificado del móvil y del PC, desinstala la app de pruebas (la oficial irá firmada con otra clave y no puede instalarse encima) y deshaz el cambio del `Caddyfile`.

## 1. Móvil: uso diario

Modelo y versión de Android: ____________

### En la app
Instala el APK, ábrela, escribe `https://<IP>` en «Conectar con tu servidor» e inicia sesión. En «Este móvil», pulsa «Hacer copia de este móvil» y confirma. Después, «Crear la primera copia» con una carpeta de prueba (`DCTest`) y «Cámara y galería», conservando lo que borres.

- [ ] **M1. Fotos con ubicación.** Haz una foto con la ubicación activada, pulsa «Copiar ahora» y descárgala desde la web. *Debe conservar la ubicación.* Niega después «ubicación de las fotos» en los permisos de la app y repite: *avisa de que falta el permiso, no copia la galería y no borra nada.*
- [ ] **M2. Permiso de carpeta perdido.** Crea otro Job con «Propagar» sobre `DCTest` y cópialo. Borra o renombra la carpeta entera y pulsa «Copiar ahora». *Avisa y nada va a la Papelera.* Devuelve la carpeta y vuelve a elegirla si la app lo pide: *sigue copiando.*
- [ ] **M3. Tarjeta SD real** (si el móvil tiene). Copia una carpeta de la tarjeta con «Propagar», extrae la tarjeta, copia otra vez y vuelve a ponerla. *Nada va a la Papelera y después sigue normal.*
- [ ] **M4. Reinicio a media copia.** Con una copia de varios cientos de MB en marcha, reinicia el móvil y desbloquéalo sin abrir la app. *La copia continúa sola más tarde (hasta unos 15 minutos o cuando Android lo permita) y todos los ficheros llegan.*
- [ ] **M5. Pasar a otro teléfono** (si tienes dos). Usa la transferencia de Android hacia un teléfono que estés configurando de cero; no restablezcas uno con datos solo para esto. *En el nuevo la app aparece sin vincular: ni servidor ni credencial.*
- [ ] **M6. Android 10** (si tienes uno). Actualiza antes «Android System WebView» o Chrome. Repite el alta, una copia y un borrado con «Propagar». *Funciona igual; con un WebView antiguo sale un aviso, no una pantalla en blanco.*

### En la web, con el navegador del móvil
Entra en `https://<IP>` con una carpeta de más de 300 ficheros y varias imágenes.

- [ ] **M7. Lista larga.** Desplázate rápido hasta el final. *Sin saltos ni huecos.*
- [ ] **M8. Pulsación larga.** Mantén pulsado un fichero para seleccionarlo, suelta y toca otro. *El primer toque de después cuenta y no abre nada por sorpresa.*
- [ ] **M9. Arrastrar y galería.** Arrastra un fichero a una carpeta; abre una foto y desliza a los lados. *Se mueve a donde toca y la galería pasa de una en una.*
- [ ] **M10. Aspecto.** Recorre Usuarios, Cuotas, Auditoría, Salud y las copias de un Dispositivo. *Nada cortado ni tapado; los botones se pulsan bien.*

Notas: ____________

## 2. Móvil: copia grande y una noche (spike 0006)

Con Android 15 o posterior. Usa la app real en vez de la mínima que pedía el issue 0006, que se escribió antes de que existiera. Necesitas `adb` ([platform-tools](https://developer.android.com/tools/releases/platform-tools)) y la depuración por USB activada. Copia `spikes/s3-android/results-template.md` como `results-<fecha>.md` y rellénalo sobre la marcha.

```bash
cd spikes/s3-android
./make-testdata.sh ./testdata 5                       # 5 GB
adb push testdata /sdcard/DCTest5
./collect-android-stats.sh reset app.devicecloud.android      # justo antes de cada prueba; desenchufa el móvil
./collect-android-stats.sh dump  app.devicecloud.android      # justo después; guarda ./android-stats
```

En cada prueba, anota la batería al empezar y al acabar, y las horas y contadores de la Ejecución en la web. Para repetir la subida, el servidor no debe tener ya esos ficheros: genera otro conjunto con `make-testdata.sh` y usa otra carpeta.

- [ ] **G1. 5 GB sin cortes.** «Copiar ahora» con la carpeta `DCTest5`; deja la app en segundo plano y la pantalla apagada. *Llegan 521 ficheros, sin errores.*
- [ ] **G2. 5 GB con cortes.** Con otro conjunto, lanza la copia y corta la conexión 10 veces desde `deploy/`: `for i in $(seq 10); do docker compose stop caddy; sleep 20; docker compose start caddy; sleep 60; done`. Pon además el modo avión un minuto. *Se reanuda sola y termina sin errores.*
- [ ] **G3. Matar la app a la mitad.** Ciérrala desde recientes y, en otra copia, con `adb shell am kill app.devicecloud.android` (con la app en segundo plano). *La siguiente vez continúa: el porcentaje no vuelve a cero.* No uses «Forzar detención»: Android impide entonces cualquier trabajo hasta que abras la app.
- [ ] **G4. 24 horas sin exención de batería.** Job cada 60 min; añade un fichero de vez en cuando y deja el móvil quieto y desenchufado toda la noche. *Anota cuántas Ejecuciones hubo, a qué horas y cuándo llegó cada fichero.* Al final, `dump`.
- [ ] **G5. 24 horas con exención.** En «Este móvil», «Quitar las restricciones de batería», y repite G4.
- [ ] **G6. Límite de 6 horas.** Con la exención puesta y una copia de la pauta que dure más de 6 h (Wi-Fi lenta o el límite de subida del Dispositivo). *Android puede pararla; lo subido se conserva y continúa después.* Anota a qué hora paró. Si no logras que dure tanto, escribe «no alcanzado».

Al terminar, pásame `results-<fecha>.md` y la carpeta `android-stats` y redacto la conclusión del spike. Revisa antes `android-stats`: el registro del teléfono puede incluir nombres de otras apps o de tus redes; no la subas al repositorio.

**Lo que esta tanda no mide:** probar otros tamaños de trozo y otro número de subidas a la vez exige compilaciones distintas de la app. Las preparo si las cifras de G1 y G2 lo aconsejan.

## 3. Navegador

- [ ] **N1. Grupos y asignaciones (0095).** *Superadmin:* crea el grupo «Familia», añade al `user` y asigna al `admin` ese usuario y un Espacio. *Admin:* solo ve sus grupos y, al añadir miembros, solo a sus usuarios. *User:* no ve Administración, y `https://<IP>/admin/groups` no le muestra nada. Borra «Familia» teniendo permisos: *pide confirmación y dice cuántos son.*
- [ ] **N2. Arrastrar una carpeta** con subcarpetas desde el explorador del sistema. *Se crea la misma estructura.*
- [ ] **N3. Fichero que cambia mientras sube.** Sube uno de más de 1 GB y añádele datos a mitad (`echo x >> fichero`). *Da un error claro; no queda un fichero mezclado.*
- [ ] **N4. PDF y vídeo** en Chrome, Firefox y Safari (los que uses). Abre un PDF y un MP4 H.264. *El PDF se ve en una pestaña y el vídeo permite saltar adelante y atrás.*
- [ ] **N5. Enlace caducado.** Abre un vídeo largo, páusalo más de una hora, que es lo que dura el enlace, y sigue. Para no esperar tanto, añade `Storage__ContentTicket__InlineMaxLifetime: "00:10:00"` al `environment` del servidor en el compose: durará 10 minutos. *Continúa o pide reintentar; no se queda colgado.* Pega la dirección antigua del vídeo en otra pestaña: *ya no vale.*
- [ ] **N6. Lector de pantalla** (NVDA, VoiceOver u Orca). Sube varios ficheros y recorre el panel «Subidas». *Dice el nombre, el progreso y los errores.*
- [ ] **N7. Contenido hostil** en Firefox, Safari y la app. Crea y sube estos ficheros, ábrelos y descárgalos desde la web:
  ```bash
  echo '<script>alert(1)</script>' > malo.html
  echo '<svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)"/>' > malo.svg
  echo hola > '<img src=x onerror=alert(1)>.txt'
  ```
  *Nunca aparece una ventana con «1» dentro de Device Cloud; HTML y SVG se descargan, no se muestran.*
- [ ] **N8. Panel de salud.** El aviso sale con menos del 10 % del disco libre. Para verlo sin llenarlo, añade `Storage__Health__FreeSpaceWarnPercent: "50"` (el máximo) al `environment` del servidor en el compose. *Sale «Queda poco espacio» en Administración → Salud.* Para el Job atrasado, crea uno cada 15 min en un Dispositivo apagado y espera unas 2 h: *aparece «Atrasado desde…».*

Notas (navegador y versión): ____________

## 4. Agente en Windows

Con un usuario **sin** permisos de administrador. Instala `devicecloud-agent-1.5.0-test-x64.msi`; Windows avisará de que no conoce al autor, porque es una versión de pruebas. Copia también la CA y vincula en una terminal nueva:

```powershell
devicecloud-agent link https://<IP> --ca-cert C:\ruta\device-cloud-ca.crt
```

- [ ] **W1. Instalación sin administrador.** *No pide contraseña de administrador y `devicecloud-agent status` funciona.*
- [ ] **W2. Sin ventana.** Cierra la sesión de Windows y vuelve a entrar. *No aparece ninguna consola, ni un parpadeo, y `status` dice que el agente está en marcha.*
- [ ] **W3. Otro disco con la misma letra.** Copia con «Propagar» una carpeta de una memoria USB (por ejemplo `E:\Fotos`). Quítala, pon otra con la misma letra y una carpeta `Fotos` distinta, y ejecuta `devicecloud-agent run-now --wait`. *Avisa de que ya no es la misma carpeta y nada va a la Papelera.*
- [ ] **W4. Desvincular con otra orden en espera.** Con un Job de varios GB, ejecuta `devicecloud-agent run-now --wait` en una terminal y `devicecloud-agent unlink` en otra. *Las dos terminan, sin quedarse colgadas, y el Dispositivo queda pendiente de revincular.*
- [ ] **W5. Desinstalar.** Vincula otra vez y desinstala desde *Aplicaciones*. *Pregunta si borrar también los datos, con «No» por defecto.* Prueba «No», reinstala (*sigue vinculado*) y repite con «Sí» (*queda desvinculado*). Tus ficheros no se tocan en ningún caso.

## 5. Agente en Linux

Extrae `devicecloud-agent-1.5.0-linux-x64-test.tar.gz`, entra en la carpeta y ejecuta `./install.sh`. Después:

```bash
~/.local/bin/devicecloud-agent link https://<IP> --ca-cert <ruta>/device-cloud-ca.crt
```

- [ ] **L1. Wi-Fi medida.** Crea un Job cada 15 min con «Solo con Wi-Fi». Marca la conexión como medida (`nmcli connection modify "<nombre>" connection.metered yes` y vuelve a conectarte). *No copia a su hora.* Ponla en `no`: *copia en la siguiente.* Déjala al final como estaba (`unknown` por defecto).
- [ ] **L2. btrfs o ZFS** (si tienes un volumen). Copia una carpeta de él con «Propagar» y borra un fichero. *btrfs: el fichero va a la Papelera.* Desmonta el volumen y copia otra vez. *Nada más va a la Papelera.* En ZFS anota qué hace con el borrado: allí el agente no puede identificar el volumen con certeza.

## 6. Medidas en el portátil servidor

Desde la raíz del repositorio, con Docker en marcha y sin otras tareas pesadas:

- [ ] **P1. Rendimiento de permisos (Q56).** Objetivo: p95 por debajo de 100 ms (en la nube, 75–105).
  ```bash
  DC_RUN_PERFORMANCE=1 dotnet test tests/Integration -c Release --filter Category=Performance --logger "console;verbosity=detailed"
  ```
- [ ] **P2. Tamaño de la auditoría (Q43).** Copia la línea que empieza por `Q43 volume` (en la nube, 10 008 filas y 8,83 MB).
  ```bash
  DC_RUN_PERFORMANCE=1 dotnet test tests/Integration -c Release --filter "FullyQualifiedName~A_Run_of_10000_new_files" --logger "console;verbosity=detailed"
  ```
- [ ] **P3. Fotos HEIC (0066).** Pon 2 o 3 `.heic` de un iPhone, alguna girada, en `~/heic-pruebas`. *Pasa, y las miniaturas de `~/heic-pruebas/out` se ven derechas y sin zonas grises.* Si falla, [storage.md §18.1](../../docs/modules/storage.md) explica el mensaje.
  ```bash
  HEIC_SAMPLES_DIR=~/heic-pruebas HEIC_OUT_DIR=~/heic-pruebas/out dotnet test tests/Integration -c Release --filter "FullyQualifiedName~Real_HEIC_photos_get_both_thumbnails" --logger "console;verbosity=detailed"
  ```

Resultados: P1 ____ ms · P2 ____ filas, ____ MB · P3 ____

## 7. Publicar en un fork

- [ ] **F1.** Sigue [release-signing.md](../../docs/setup/release-signing.md) con claves **solo para el fork** y sube la etiqueta `v0.0.1-rc.1`. *La release queda como «prerelease» con el MSI, el `.deb`, el `tar.gz`, el APK, sus firmas, el manifiesto y `SHA256SUMS`, y la imagen no lleva `latest`.*
- [ ] **F2.** Descarga un paquete y comprueba su firma con `minisign -Vm`. *Es correcta.* Borra después la release, la etiqueta y la imagen del fork.

Las claves definitivas se crean aparte y se guardan con copia: si pierdes la de Android, la app instalada no podrá actualizarse.

## 8. Clientes de IA

- [ ] **I1.** Sigue la [guía de 0299](../../docs/research/06-spike-s2-mcp.md#10-verificación-con-e8) con dos programas. Es en tu equipo, sin HTTPS ni Internet. *Las once pruebas salen como dice la tabla; apunta lo que no.*

## Lo que todavía no se puede probar

- **Panel de salud con S3:** espera a que se elija el motor (spike 0002) y a 0047.

## Firmar la app de pruebas

Descarga el artefacto `android-release-unsigned` de la CI y extráelo. Hacen falta JDK 17 y las `build-tools` de Android. La clave es de usar y tirar; **no uses la de las publicaciones**:

```bash
keytool -genkeypair -keystore pruebas.p12 -storetype PKCS12 -alias pruebas -keyalg RSA -keysize 3072 -validity 365 -dname "CN=Device Cloud TEST ONLY"
$ANDROID_HOME/build-tools/36.0.0/zipalign -f -p 4 app-release-unsigned.apk alineada.apk
$ANDROID_HOME/build-tools/36.0.0/apksigner sign --ks pruebas.p12 --out devicecloud-android-PRUEBAS.apk alineada.apk
adb install devicecloud-android-PRUEBAS.apk
```
