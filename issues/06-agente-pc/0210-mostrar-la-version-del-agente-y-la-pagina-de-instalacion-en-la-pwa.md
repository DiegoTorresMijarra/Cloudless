---
id: 0210
titulo: Mostrar la versión del agente y la página de instalación en la PWA
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0027]
depende_de: [0037, 0169, 0181]
estado: pendiente
---

## Contexto
Sin UI local, el estado completo del agente se ve en la PWA. Decisión del usuario: el servidor sirve los instaladores y la PWA muestra la versión del agente y si hay una nueva. Ver [pwa.md §14](../../docs/modules/pwa.md#14-ampliaciones-de-e6).

## Alcance
- Ruta `/devices/install`: tarjetas por paquete del catálogo (versión, tamaño, SHA-256 y su firma `.minisig`), **clave pública de minisign** con botón de copiar (decisión del usuario U3, 2026-11-09, revisión del PR #14), descarga con `fetch` + `Authorization` + `Blob` con progreso, instrucciones por plataforma (**verificar la firma antes de extraer o ejecutar**, instalar, `startup enable`, `link` con el código por teclado), aviso de que el SHA-256 solo detecta corrupción y de comparar la clave con la de la documentación, botón «Generar código» de 0037 y la URL del servidor; catálogo vacío.
- Sección «Agente» en el detalle del Dispositivo: versión, sistema, `reportedAt`, distintivo de versión nueva con enlace y aviso de protocolo rechazado.
- Traducción de los `client_*` nuevos de E6 en el informe de 0170 y de los códigos de error nuevos.

## Fuera de alcance
- Límite de subida (0211).

## Criterios de aceptación
```gherkin
Escenario: descargar el MSI
  Dado "lucia" en /devices/install con un catálogo de tres paquetes
  Cuando pulsa Descargar en el de Windows
  Entonces el navegador guarda devicecloud-agent-<versión>-win-x64.msi, la página ofrece su .minisig, muestra la clave pública y la orden minisign -Vm para verificarla antes de ejecutarlo

Escenario: versión nueva en el detalle del Dispositivo
  Dado el "Portátil" con agente 1.4.2 y el catálogo 1.5.0
  Cuando "lucia" abre su detalle
  Entonces ve la versión 1.4.2 y "Hay una versión nueva (1.5.0)" con enlace a /devices/install

Escenario: protocolo rechazado
  Dado protocolRejectedAt posterior a la última conexión correcta
  Cuando abre el detalle
  Entonces ve el aviso "Este agente usa un protocolo que el servidor ya no admite: actualízalo"

Escenario: error, catálogo vacío
  Dado un servidor sin paquetes
  Cuando abre /devices/install
  Entonces ve "Este servidor no tiene paquetes del agente"

Escenario: permiso denegado, admin gestor
  Dado "ana", admin gestor de "lucia"
  Cuando abre el detalle del "Portátil"
  Entonces ve la sección Agente en solo lectura y no ve el botón Generar código para "lucia"

Escenario: accesibilidad
  Dado /devices/install en tema claro y oscuro
  Cuando se pasa axe
  Entonces no hay infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Componentes con Vitest (estados del catálogo, distintivos) |
| E2E | Playwright con axe contra el stack de 0014 con un catálogo de pruebas montado en `Agent:PackagesPath` |

## Notas de diseño
- La descarga no usa tickets de descarga (no es contenido de usuario) ni guarda nada en `localStorage` o `IndexedDB`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
