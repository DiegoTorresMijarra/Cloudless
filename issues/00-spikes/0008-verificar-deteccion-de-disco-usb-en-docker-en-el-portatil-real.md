---
id: 0008
titulo: Verificar la detección en caliente de un disco USB en Docker en el portátil real (se ejecuta en local)
epica: Spikes previos (S4 Disco externo en Docker)
tipo: spike
tamaño: S
adrs: [ADR-0019, ADR-0018]
depende_de: [0007]
estado: pendiente
---

## Contexto
La detección de un USB real depende de kernel, udisks2, sistema de ficheros y de cómo Docker gestiona la propagación. **Lo ejecuta el usuario en el portátil NAS real**; el agente solo prepara scripts y plantilla (`spikes/s4-usb-docker/`).

## Alcance (se ejecuta en local)
1. `./check-host.sh /media` y anotar `findmnt -o TARGET,PROPAGATION` (si es `private`, `mount --make-rshared`).
2. `./verify-in-container.sh /media 180` y conectar/desconectar un disco USB con el contenedor en marcha.
3. Probar el bind `rslave` en el compose (bloque comentado en `deploy/docker-compose.yml`) con el contenedor del servidor cuando exista, en lugar de `alpine`.
4. **`fsUuid`**: para exFAT, NTFS y ext4, obtener el UUID del sistema de ficheros con `blkid`, con `/proc/self/mountinfo` y con `/dev/disk/by-uuid`, y anotar si el contenedor lo puede obtener (sección «Identidad del sistema de ficheros» de la plantilla). De ello depende el disparo «al conectar» de los Destinos del servidor (U3 de E10).
5. Rellenar `results-template.md`: hot-plug, prueba de escritura (crear, modificar y borrar un fichero desde el contenedor, README del spike paso 4), desmontaje limpio, retirada sin expulsar, dos discos, exFAT/NTFS/ext4, nombres largos y Unicode, ruta distinta por sesión (`/media/<usuario>/<etiqueta>`).
6. Redactar el procedimiento de despliegue en `docs/setup/disco-externo.md` (requisitos del host, configuración del compose, limitaciones).

## Fuera de alcance
- Lógica de export y de detección del marcador `DeviceCloud-Export/.devicecloud-target.json` (E10); export desde el agente PC.

## Criterios de aceptación
```gherkin
Escenario: disco conectado en caliente
  Dado el contenedor en marcha con /media montado con rslave y en lectura y escritura
  Cuando se conecta el disco USB y el sistema lo monta
  Entonces el contenido aparece en el contenedor en menos de 5 s sin reiniciarlo

Escenario: el servidor puede escribir en el disco
  Dado un disco conectado y visible en el contenedor, con el marcador DeviceCloud-Export/.devicecloud-target.json
  Cuando desde el contenedor se lee el marcador y se crea, se modifica y se borra un fichero en DeviceCloud-Export/
  Entonces el marcador se lee, cada cambio se ve en el host y persiste tras desmontar y volver a montar el disco, sin errores "Read-only file system"

Escenario: disco desconectado
  Dado un disco visible en el contenedor
  Cuando se expulsa desde el host
  Entonces desaparece del contenedor sin errores "Device or resource busy" y sin procesos colgados

Escenario: propagación private en el host
  Dado un host donde /media tiene propagación private
  Cuando se ejecuta check-host.sh
  Entonces el diagnóstico indica la propagación y, tras aplicar mount --make-rshared, la prueba pasa

Escenario: spike fallido o inconcluyente
  Dado que el disco no aparece en el contenedor tras corregir la propagación, o udisks2 monta en rutas imprevisibles
  Cuando se redacta la conclusión
  Entonces el resultado se marca "inconcluyente" con kernel, Docker (¿rootless?), udisks2 y FS probados, y se añade una pregunta abierta en 04-handoff sin modificar ADR-0019
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Manual | Tabla de `results-template.md` en el portátil real |

## Notas de diseño
- Si Docker es rootless, la propagación puede no ser posible: documentar la alternativa (servicio systemd que monte en una ruta fija).
- **Propuesta de E10** (revisión del PR #22, U3; no cambia el alcance de este spike): si se puede, probar también a montar `/dev/disk/by-uuid` del host **en solo lectura** dentro del contenedor y anotar si el servidor obtiene así el UUID del sistema de ficheros de cada disco. Mientras no haya UUID, los Destinos del servidor usan la identidad de reserva (tipo y tamaño) y no tienen disparo «al conectar» ([replication.md §9.1](../../docs/modules/replication.md#91-detección-de-discos-en-el-servidor-a-revisar-con-s4), 0360).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
