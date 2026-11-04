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
4. Rellenar `results-template.md`: hot-plug, desmontaje limpio, retirada sin expulsar, dos discos, exFAT/NTFS/ext4, nombres largos y Unicode, ruta distinta por sesión (`/media/<usuario>/<etiqueta>`).
5. Redactar el procedimiento de despliegue en `docs/setup/disco-externo.md` (requisitos del host, configuración del compose, limitaciones).

## Fuera de alcance
- Lógica de export y del marcador `.devicecloud-disk` (E10); export desde el agente PC.

## Criterios de aceptación
```gherkin
Escenario: disco conectado en caliente
  Dado el contenedor en marcha con /media montado con rslave
  Cuando se conecta el disco USB y el sistema lo monta
  Entonces el contenido aparece en el contenedor en menos de 5 s sin reiniciarlo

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

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
