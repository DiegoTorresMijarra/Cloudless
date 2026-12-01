# Spike S6: decodificación HEIC y biblioteca de imágenes para miniaturas

Issue: 0065. Cierra la pregunta Q41. Fecha de la medición: 2026-12-01. Entorno: contenedor Linux x64 de 4 núcleos, .NET 10, sin GPU.

## 1. Resumen y recomendación

| Pregunta | Respuesta |
|---|---|
| ¿Biblioteca para JPEG, PNG y WebP? | **SkiaSharp 4.158.0** (MIT): 3 a 10 veces más rápida y con la mitad de memoria que Magick.NET en JPEG y WebP, y unos 13 MB de binarios. |
| ¿HEIC con Magick.NET? | **Sí, con condiciones.** Magick.NET 15.1.1 decodifica HEIC 8 bits, 10 bits, con varias imágenes y con miniatura embebida, con orientación correcta. SkiaSharp no decodifica HEIC (`Unsupported`). |
| Coste de HEIC | Unos **41,6 MB** de binarios añadidos (15,7 MB comprimidos), 1,4 s y 180 MB de RAM por imagen de 12 MP, 3,7 s y 520 MB por 48 MP. |
| Seguridad | `dotnet list package --vulnerable --include-transitive` no reporta nada para ninguna de las dos. No se pudo consultar GitHub Advisories desde este entorno (403 del proxy): ver §8. |
| Condiciones para 0066 | Sonda de cabecera y límite de píxeles antes de decodificar, tratar los avisos de Magick como error, concurrencia 1, `SkiaSharp.NativeAssets.Linux.NoDependencies` en la imagen `aspnet`, y revisión legal de HEVC/LGPL (§7). |

Escenarios del issue: «HEIC viable» se cumple (0066 incluye HEIC con Magick.NET solo para HEIC). Ninguna biblioteca se descarta por seguridad. Quedan sin validar los HEIC reales de iPhone (rejilla, mapa de ganancia HDR, Live Photo): ver §6.

## 2. Procedimiento reproducible

Todo el código está en `spikes/s6-heic/` (fuera de `DeviceCloud.slnx` y de la CI).

```bash
# 1. Herramientas para generar muestras (Ubuntu/Debian)
apt-get install -y imagemagick libheif-examples libheif-plugin-x265 python3
# 2. Muestras sintéticas (nada de terceros): plasma + ruido, marcador rojo en la esquina
spikes/s6-heic/make-samples.sh
# 3. Compilar el arnés (Magick.NET Q16; la variante Q8 se midió una vez y se quitó del CPM;
#    -p:SkiaNative=NoDependencies para SkiaSharp sin libfontconfig)
cd spikes/s6-heic && dotnet build -c Release
# 4. Medir: un proceso por pareja (biblioteca, fichero), mediana de 5 ejecuciones
./run-benchmarks.sh 5          # escribe results/timings.tsv y results/quality.tsv
# 5. Tamaño añadido
dotnet publish -c Release -r linux-x64 --self-contained false -o publish-q16
dotnet publish -c Release -r linux-x64 --self-contained false -p:SkiaNative=NoDependencies -o publish-nodeps
# 6. Imagen real del servidor
docker run --rm -v $PWD:/w -w /w mirror.gcr.io/mcr.microsoft.com/dotnet/aspnet:10.0 \
  dotnet publish-nodeps/s6-heic-harness.dll --lib skia --file samples/photo12.jpg --out out/d --repeat 3 --threads 1
```

Las muestras (`samples/`) son: JPEG, PNG, WebP y HEIC de 12 MP (4000x3000) y 48 MP; JPEG con EXIF orientación 6; HEIC de 10 bits; HEIC con varias imágenes; HEIC con miniatura embebida; una bomba PNG de 150 MP (15000x10000, de pocos KB); un fichero basura con extensión `.jpg`; y un JPEG truncado. El marcador rojo está en la esquina superior izquierda almacenada, lo que permite comprobar la orientación tras decodificar.

Cada prototipo hace lo que exige storage.md §6.10: sonda de cabecera, límite de 100 MP, una sola decodificación, orientación EXIF, sin metadatos, nunca ampliar, WebP calidad 80 en S (256 px) y M (1024 px). El tiempo incluye decodificar, redimensionar y codificar ambas miniaturas.

## 3. Resultados de rendimiento

Mediana de 5 ejecuciones, 1 hilo de Magick. La RAM es el RSS máximo del proceso (incluye el runtime, unos 45 MB). Con 4 hilos de Magick las cifras fueron iguales.

| Formato | MP | SkiaSharp tiempo / RAM | Magick.NET tiempo / RAM |
|---|---|---|---|
| JPEG | 12 | 236 ms / 54 MiB | 370 ms / 110 MiB |
| JPEG con EXIF 6 | 12 | 268 ms / 54 MiB | n/m (orientación OK) |
| JPEG | 48 | 394 ms / 54 MiB | 494 ms / 116 MiB |
| PNG | 12 | 547 ms / 154 MiB | 1146 ms / 251 MiB |
| PNG | 48 | 1356 ms / 471 MiB | 3024 ms / 730 MiB |
| WebP | 12 | 248 ms / 55 MiB | 616 ms / 194 MiB |
| WebP | 48 | 523 ms / 56 MiB | 1409 ms / 539 MiB |
| HEIC 8 bits | 12 | `Unsupported` | 1431 ms / 178 MiB |
| HEIC 10 bits | 12 | `Unsupported` | 1637 ms / 230 MiB |
| HEIC varias imágenes | 12 | `Unsupported` | 1498 ms / 172 MiB |
| HEIC con miniatura embebida | 12 | `Unsupported` | 1517 ms / 196 MiB |
| HEIC | 48 | `Unsupported` | 3745 ms / 520 MiB |

Notas:

- SkiaSharp decodifica JPEG a escala reducida (`SKCodec.GetScaledDimensions`), por eso su coste casi no depende de los megapíxeles.
- PNG y HEIC no admiten decodificación a escala: la memoria crece con los píxeles. Extrapolado a 100 MP (el límite), PNG y HEIC rondan **1 GB o más** por tarea; por eso la concurrencia de miniaturas debe seguir en 1 (§8 de storage.md) y el límite de 256 MiB del tamaño de fichero no protege la RAM.
- La primera ejecución de cada proceso es más lenta (JIT y carga de nativos); la tabla usa la mediana.

## 4. Calidad, orientación y robustez

| Prueba | SkiaSharp | Magick.NET |
|---|---|---|
| PSNR de M contra una referencia Lanczos (ImageMagick CLI) | 34,6 a 35,2 dB | 34,6 a 35,2 dB; diferencia entre bibliotecas de 0,1 a 0,25 dB (máx. en la muestra WebP: 36,5 frente a 36,7) |
| Tamaño WebP calidad 80 | M 44 a 53 KB, S 4,5 a 5,3 KB | igual (mismo libwebp) |
| EXIF orientación 6 | Marcador en la esquina superior derecha: correcto | Correcto (`AutoOrient`) |
| Bomba de 150 MP | `TooLarge` en unos 30 ms (sonda de cabecera) | `TooLarge` en unos 30 ms |
| Fichero basura `.jpg` | `Unsupported` | `Unsupported` |
| JPEG truncado | `Failed` (entrada truncada) | **Devuelve `Ready` con una imagen gris parcial** si no se tratan los avisos como error; con el manejador de `Warning` del arnés pasa a `Failed` |

Calidad: sin diferencia apreciable entre bibliotecas. El PSNR de unos 35 dB es normal para WebP 80 sobre ruido gaussiano sintético.

Magick.NET **no tiene límite de píxeles propio** activo por defecto: la sonda (`MagickImageInfo`) y el límite de 100 MP deben hacerse antes de leer la imagen, como indica §6.10.

## 5. Tamaño añadido (publicación `linux-x64`, medido con `dotnet publish`)

| Opción | Binarios añadidos | Comprimido (gzip) | Notas |
|---|---|---|---|
| SkiaSharp + `NativeAssets.Linux` | unos 13 MB (`libSkiaSharp.so` 12,4 MB + `SkiaSharp.dll` 0,57 MB) | 4,9 MB el nativo | Falla en `aspnet:10.0`: falta libfontconfig (ver abajo) |
| SkiaSharp + `NativeAssets.Linux.NoDependencies` | igual | igual | Funciona en `aspnet:10.0` |
| Magick.NET Q16 | unos **41,6 MB** (nativo 38,9 MB + `Magick.NET.Core` 1,17 MB + `Magick.NET-Q16` 1,54 MB) | 15,7 MB el nativo | Directorio publicado total 53,5 MB |
| Magick.NET Q8 | unos 41,5 MB (nativo 38,8 MB) | similar | Directorio total 53,4 MB: el ahorro es despreciable |

El tamaño en la imagen Docker es el de estos ficheros (el nativo se copia sin comprimir en una capa; la capa se comprime al subirla). No se reconstruyó la imagen del Host; la cifra se estima a partir de los ficheros.

**Q16 frente a Q8.** La diferencia de tamaño es nula y Q16 conserva los 16 bits por canal (HEIC de 10 bits sin pérdida antes de reducir). Recomendación: Q16.

**Trampa de SkiaSharp en `aspnet:10.0`.** Con `SkiaSharp.NativeAssets.Linux`, `libSkiaSharp.so` necesita libfontconfig (y otras), que no están en la imagen `aspnet:10.0` (Ubuntu 24.04). El resultado es `TypeInitializationException` al primer uso. Con `SkiaSharp.NativeAssets.Linux.NoDependencies` funciona: JPEG 12 MP en 264 ms y 53 MiB; Magick HEIC 12 MP en 1498 ms y 173 MiB, ambos en la imagen real. Recomendación: usar la variante `NoDependencies` en el Host. Esto requiere aprobar el paquete adicional (ver «Decisiones»).

## 6. HEIC: qué se validó y qué no

Validado: HEIC 8 bits, 10 bits, varias imágenes en un fichero (se usa la principal), miniatura embebida, orientación, límites. Los HEIC se generaron con `heif-enc` (libheif 1.17 y el plugin x265).

**No validado**: libheif 1.17 no sabe escribir imágenes en rejilla (`grid`) ni mapas de ganancia HDR, así que no se pudieron fabricar los ficheros que escribe un iPhone (rejilla de teselas, HDR con mapa de ganancia, Live Photo). La biblioteca que lleva Magick.NET (libheif 1.23.7) sí los lee, pero no se probó con un fichero real. **Propuesta**: antes de cerrar 0066, el usuario prueba 2 o 3 HEIC reales de su móvil con el arnés (`dotnet s6-heic-harness.dll --lib magick --file <ruta> --out out/x --repeat 1 --threads 1`). No se versionan imágenes de terceros.

## 7. Licencias

| Componente | Licencia | Comentario |
|---|---|---|
| SkiaSharp 4.158.0 | MIT | Skia es BSD-3. Sin obligaciones relevantes más allá del aviso. |
| Magick.NET 15.1.1 | Apache-2.0 | Incluye ImageMagick 7.1.2-36 (licencia ImageMagick, permisiva). |
| libheif 1.23.7 dentro del nativo | LGPL-3.0 | Enlazada **estáticamente** dentro de `Magick.Native-*.so`. |
| libde265 1.1.3 dentro del nativo | LGPL-3.0 | Ídem. |
| libwebp, libjpeg-turbo y otras | BSD / IJG / zlib | Permisivas; ver `Notice.txt` del paquete. |

Puntos a revisar (no es asesoramiento legal):

- **LGPL**: el nativo es un `.so` separado y sustituible, lo que facilita cumplir la LGPL para un servicio autoalojado que no se redistribuye. Si el proyecto se distribuye como imagen Docker pública habría que incluir los avisos y el acceso al código de esas bibliotecas. El repositorio no tiene fichero de licencia aún.
- **HEVC**: HEIC usa HEVC, sujeto a grupos de patentes. Para un uso doméstico y autoalojado el riesgo es bajo, pero si se distribuye una imagen pública conviene revisarlo. Es un motivo adicional para mantener HEIC aislado y desactivable: si falla o se retira, HEIC queda `Unsupported` (escenario «spike fallido»).

## 8. Avisos de seguridad

- `dotnet list package --vulnerable --include-transitive` sobre el arnés: sin paquetes vulnerables (SkiaSharp, Magick.NET y transitivos).
- La API de GitHub Advisories devolvió 403 desde el proxy del entorno, así que no hay referencias GHSA verificadas. **Propuesta**: que el PM o el usuario consulte las advisories de `dlemstra/Magick.NET` y `mono/SkiaSharp` antes de integrar; el audit de NuGet de la CI cubre el resto.
- Superficie de ataque: ambas decodifican datos no confiables dentro del proceso. Mitigaciones ya previstas en §6.10 (límites de píxeles y tamaño, tiempo máximo de 60 s, concurrencia 1) más las de §9.

## 9. Indicaciones para 0066

1. Sonda de cabecera (`SKCodec` o `MagickImageInfo`) y rechazo por encima de 100 MP antes de decodificar. Tiempo del rechazo: unos 30 ms.
2. Magick: leer con manejador `Warning` y tratar cualquier aviso como `Failed` (un JPEG truncado devuelve una imagen gris si no).
3. Magick solo para HEIC; el resto con SkiaSharp. JPEG: usar decodificación a escala (`GetScaledDimensions`).
4. Magick: `ResourceLimits` (memoria, área) además de la sonda; `Strip()` y `AutoOrient()` antes de reducir; `jpeg:size` no hace falta para HEIC.
5. Concurrencia de miniaturas 1; presupuesto de memoria de 1 GB o más por tarea a 100 MP.
6. Paquete nativo de Skia: `NoDependencies`; Magick: `Magick.NET-Q16-AnyCPU`.
7. Puerto con suite de contrato (ADR-0017) para el generador de miniaturas; los dos adaptadores se eligen por tipo MIME.
8. Si falla la decodificación en un entorno concreto, el resultado es `Unsupported` y no bloquea la copia.

## 10. Limitaciones del spike

- Imágenes sintéticas, no fotos reales: los tiempos de codificación pueden variar algo con contenido real.
- Un solo contenedor de 4 núcleos; el portátil NAS será más lento. Las proporciones entre bibliotecas deberían conservarse, los tiempos absolutos no.
- HEIC de iPhone reales sin probar (§6).
- Tamaño de la imagen Docker estimado, no medido.
- Sin referencias GHSA verificadas (§8).

## 11. Decisión del usuario (2026-12-01)

- **HEIC con Magick.NET Q16, sí, desactivable**: 0066 lo incorpora detrás de un ajuste; desactivado, HEIC queda `Unsupported`. El usuario prueba 2 o 3 HEIC reales de su iPhone con el arnés antes de cerrar 0066.
- **SkiaSharp con `SkiaSharp.NativeAssets.Linux.NoDependencies`** (aprobado), sin tocar el Dockerfile.
- **`Magick.NET-Q8-AnyCPU` fuera del CPM**: la medición de Q8 de la §7 queda como dato histórico; el arnés ya no la reproduce.
