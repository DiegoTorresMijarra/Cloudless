---
id: 0211
titulo: Configurar el límite de subida de un Dispositivo desde la PWA
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0027]
depende_de: [0169, 0179]
estado: pendiente
---

## Contexto
Decisión del usuario: límite de ancho de banda de subida opcional por Dispositivo, configurable desde la PWA. Ver [pwa.md §14](../../docs/modules/pwa.md#14-ampliaciones-de-e6) y [backup.md §15.1](../../docs/modules/backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda).

## Alcance
- Sección «Límite de subida» en el detalle del Dispositivo: «Sin límite», 1, 2, 5, 10, 20 y 50 Mbit/s y «Otro» (Mbit/s convertidos a bytes por segundo), validación con el rango del servidor, guardado con `If-Match`, aviso de que el agente lo recoge en su siguiente consulta.
- Solo lectura para el superadmin y el admin gestor; mensajes de `invalid_bandwidth_limit`, `device_settings_not_manageable`, `device_not_active` y `412`.
- Texto de ayuda junto a «Ejecutar ahora» (0169): el agente lo ejecuta aunque no se cumplan «solo Wi-Fi» y «solo cargando» (decisión del agente, revisión del PR #14, N14).
- Texto de la sección: el límite lo aplica solo el agente, para no saturar la conexión de casa (decisión del agente, D4).

## Fuera de alcance
- Lado servidor (0179) y aplicación en el agente (0199).

## Criterios de aceptación
```gherkin
Escenario: fijar 10 Mbit/s
  Dado "lucia" en el detalle del "Portátil" sin límite
  Cuando elige 10 Mbit/s y guarda
  Entonces la API recibe 1250000 bytes por segundo con If-Match y la sección muestra 10 Mbit/s

Escenario: valor propio y sin límite
  Dado "lucia" en el detalle del "Portátil" con 10 Mbit/s
  Cuando elige «Otro» con 3 Mbit/s y guarda, y después «Sin límite»
  Entonces la API recibe 375000 y luego null, y la sección muestra «Sin límite»

Escenario: texto de ayuda de «Ejecutar ahora»
  Dado el detalle del Dispositivo con «Ejecutar ahora» (0169)
  Cuando se muestra la sección
  Entonces el texto de ayuda dice que el agente la ejecuta aunque no se cumplan «solo Wi-Fi» y «solo cargando», y que el límite lo aplica solo el agente

Escenario: error, valor fuera de rango
  Dado "lucia"
  Cuando escribe 0,1 Mbit/s en Otro
  Entonces el formulario no envía nada y muestra el mínimo admitido

Escenario: cambio concurrente
  Dado que otra pestaña cambió el límite
  Cuando "lucia" guarda
  Entonces ve "Alguien lo cambió: recarga" (412)

Escenario: permiso denegado al admin gestor
  Dado un admin gestor que puede leer el Dispositivo de "lucia"
  Cuando abre su detalle
  Entonces ve el límite en solo lectura y, si llama a PUT, 403 device_settings_not_manageable

Escenario: error, Dispositivo revocado
  Dado un Dispositivo revocado
  Cuando "lucia" intenta guardar un límite
  Entonces 409 device_not_active y la PWA muestra su mensaje

Escenario: permiso denegado al superadmin
  Dado el superadmin en el detalle del "Portátil" de "lucia"
  Cuando abre la sección
  Entonces ve el valor sin poder cambiarlo

Escenario: accesibilidad
  Dado la sección en tema claro y oscuro
  Cuando se pasa axe
  Entonces no hay infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Conversión de Mbit/s a bytes por segundo y validación |
| E2E | Playwright con axe contra el stack de 0014 |

## Notas de diseño
- 1 Mbit/s = 125 000 bytes/s.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
