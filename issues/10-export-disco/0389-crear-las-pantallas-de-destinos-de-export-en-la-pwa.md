---
id: 0389
titulo: Crear las pantallas de Destinos de export en la PWA con aviso de export en claro y contraseña para el volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0027, ADR-0042]
depende_de: [0153, 0306, 0361, 0375]
estado: pendiente
---

## Contexto
Decisión del usuario: disco y alcance se configuran desde la PWA; la PWA avisa del export en claro al registrar el disco. Ver [pwa.md §18](../../docs/modules/pwa.md#18-ampliaciones-de-e10).

## Alcance
- Rutas `/exports`, `/exports/new` y `/exports/:targetId` (detalle y edición, desactivar, baja, adoptar) y entrada «Discos de export» en Dispositivos.
- Asistente de alta: ubicación (servidor solo para el superadmin; PCs propios Windows o Linux), disco detectado, alcance con el selector de E5, Versiones, volcado (solo servidor completo), disparo y pauta, verificación y papelera, aviso en claro con casilla obligatoria (§18.2), contraseña con el diálogo de 0306 (`export_dump`) si lleva volcado.
- Revisión del PR #22 ([pwa.md §18.1](../../docs/modules/pwa.md#181-rutas-nuevas)): «Al conectar» desactivado con su explicación en los discos del servidor sin `fsUuid` (U3); raíces «sin acceso»; aviso de la carpeta previa que se renombra; «Reactivar» en los Destinos `Disabled(server_restored)`.
- Errores nuevos de §18.4; axe sin infracciones `serious` ni `critical`.

## Fuera de alcance
- Ejecuciones e informes (0390).

## Criterios de aceptación
```gherkin
Escenario: alta en un PC
  Dado "ana" en la PWA con su portátil informando "USB-ANA"
  Cuando completa el asistente con la carpeta "Fotos" y marca «Lo entiendo»
  Entonces el Destino aparece en /exports como «Pendiente de marcador» y después «Conectado»

Escenario: aviso obligatorio
  Cuando no marca «Lo entiendo»
  Entonces el botón «Registrar» sigue desactivado

Escenario: volcado con contraseña
  Dado el superadmin registrando un disco del servidor con volcado
  Cuando llega al final
  Entonces la PWA pide su contraseña y, con una incorrecta, muestra el error de 0306 sin registrar

Escenario: al conectar sin UUID
  Dado un disco del servidor con hasFsUuid = false
  Cuando el superadmin llega al paso del disparo
  Entonces «Al conectar» aparece desactivado con la explicación y puede elegir manual o programado

Escenario: permiso denegado, usuario normal y el servidor
  Dado "luis" (user)
  Cuando abre /exports/new
  Entonces no ve la opción «Disco del servidor»

Escenario: error, disco ya registrado
  Cuando el servidor responde disk_already_registered
  Entonces se muestra «Este disco ya está registrado como otro destino de export»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Componentes | Asistente, validaciones, aviso, diálogo de contraseña, axe en claro y oscuro |

## Notas de diseño
- La prueba de reautenticación solo vive en memoria y se descarta al usarla.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
