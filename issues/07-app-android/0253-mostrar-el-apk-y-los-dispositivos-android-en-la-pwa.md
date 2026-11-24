---
id: 0253
titulo: Mostrar el APK en la página de instalación y traducir lo nuevo de los Dispositivos Android en la PWA
epica: E7 App Android
tipo: feature
tamaño: S
adrs: [ADR-0010, ADR-0027, ADR-0033]
depende_de: [0170, 0210, 0221, 0246]
estado: pendiente
---

## Contexto
La página de instalación de E6 (0210) muestra los paquetes del PC; el usuario instala la app la primera vez desde ahí. Ver [pwa.md §15.3](../../docs/modules/pwa.md#153-cambios-en-pantallas-existentes).

## Alcance
- Tarjeta del APK en `/devices/install`: versión, tamaño, SHA-256, `.minisig` y **huella del certificado de firma**; instrucciones de la primera instalación (descargar en el móvil, permitir instalar apps desconocidas al navegador, comprobar la huella con `apksigner verify --print-certs` o la firma con `minisign` en un PC) y aviso de que la huella y la clave que muestra la PWA las sirve el servidor (compararlas con la documentación).
- Sección «Agente» de un Dispositivo Android con producto `devicecloud-android` y su arquitectura.
- Texto de `client_source_access_lost` en el informe (0170) y de los códigos del puente en la tabla de errores.

## Fuera de alcance
- Pantallas del APK (0244–0251).

## Criterios de aceptación
```gherkin
Escenario: tarjeta del APK
  Dado el catálogo con el APK 1.1.0
  Cuando "lucia" abre /devices/install
  Entonces ve la tarjeta de Android con versión, tamaño, SHA-256, firma y la huella del certificado con botón de copiar

Escenario: informe con permiso perdido
  Dado un informe con client_source_access_lost en «Cámara y galería»
  Cuando "lucia" lo abre
  Entonces ve «La app perdió el permiso sobre este origen… No se ha borrado nada»

Escenario: error, catálogo sin APK
  Dado un catálogo sin entrada apk
  Cuando "lucia" abre /devices/install
  Entonces la tarjeta de Android dice «Este servidor no tiene la app Android»

Escenario: permiso denegado a ver el informe ajeno
  Dado el admin gestor de "lucia"
  Cuando abre el informe del Pixel
  Entonces ve la incidencia sin clientPath, como en E5

Escenario: Dispositivo Android en la sección «Agente»
  Dado el Pixel con la app 1.0.0 y updateAvailable
  Cuando "lucia" abre su detalle
  Entonces ve «devicecloud-android 1.0.0 (arm64)» y «Hay una versión nueva (1.1.0)»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Textos y tarjeta |
| E2E (Playwright) | Página de instalación con y sin APK, informe con la incidencia, axe en tema claro y oscuro |

## Notas de diseño
- Sin cambios en el servidor (los campos llegan con 0221).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
