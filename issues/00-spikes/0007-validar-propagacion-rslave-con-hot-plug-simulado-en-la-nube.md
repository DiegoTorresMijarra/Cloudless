---
id: 0007
titulo: Validar la propagación rslave con un hot-plug simulado (se ejecuta en la nube)
epica: Spikes previos (S4 Disco externo en Docker)
tipo: spike
tamaño: S
adrs: [ADR-0019]
depende_de: []
estado: pendiente
---

## Contexto
ADR-0019 prevé el montaje del host en el contenedor con propagación `rslave`, de **lectura y escritura** (el servidor escribe el export en el disco), y el marcador `DeviceCloud-Export/.devicecloud-target.json`. Sin USB real se puede validar el mecanismo con un `tmpfs` montado en caliente sobre un directorio `shared`. La Fase 0 dejó `spikes/s4-usb-docker/simulate-hotplug.sh`; este issue lo integra y documenta.

## Alcance (se ejecuta en la nube)
- Ejecutar `simulate-hotplug.sh` y guardar la salida (en la Fase 0 dio `rslave propagation OK` en Docker 29.9.2 como root).
- Integrar la prueba como test de integración condicional en `tests/Integration/`, con `Skip` explícito cuando el entorno no permita montar.
- Añadir al README del spike qué demuestra y qué NO demuestra la simulación (udisks2, USB real, exFAT/NTFS, retirada sin expulsar).
- Probar el bloque `rslave` del compose con el servicio del servidor cuando exista (depende del issue 0012); hasta entonces se prueba con un contenedor `alpine`.

## Fuera de alcance
- Disco USB real (issue 0008).
- Implementar la detección del marcador `DeviceCloud-Export/.devicecloud-target.json` (ADR-0019) en el servidor (E10).

## Criterios de aceptación
```gherkin
Escenario: el montaje en caliente es visible dentro del contenedor
  Dado un contenedor iniciado con bind-propagation=rslave sobre un directorio shared del host
  Cuando se monta un tmpfs en un subdirectorio después de iniciar el contenedor
  Entonces el marcador DeviceCloud-Export/.devicecloud-target.json del tmpfs es visible dentro del contenedor y desaparece al desmontar

Escenario: el montaje es de lectura y escritura
  Dado el tmpfs montado en caliente y visible dentro del contenedor
  Cuando desde el contenedor se crea, se modifica y se borra un fichero en DeviceCloud-Export/
  Entonces cada paso se refleja en el host (contenido "created", luego "modified", luego el fichero no existe) y el script termina con código 0

Escenario: montaje de solo lectura
  Dado un contenedor iniciado con el bind de /media en modo readonly
  Cuando se intenta crear un fichero en el disco desde el contenedor
  Entonces la escritura falla con "Read-only file system" y el script termina con código 1 indicando el fallo de escritura

Escenario: sin propagación shared en el host
  Dado un directorio del host con propagación private
  Cuando se repite la prueba
  Entonces el montaje no es visible dentro del contenedor y el script lo diagnostica con findmnt -o TARGET,PROPAGATION

Escenario: spike fallido o inconcluyente (el entorno no permite montar)
  Dado un entorno sin CAP_SYS_ADMIN
  Cuando se ejecuta el script
  Entonces termina con código 2 y un mensaje claro, y el test de integración se omite con Skip explícito, nunca en verde silencioso
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Test con mount real (omitido sin privilegios) con el mismo mecanismo que el script, incluida la prueba de crear, modificar y borrar un fichero desde el contenedor |

## Notas de diseño
- La propagación `shared` del host depende de la distribución (systemd la deja `shared` en `/`).
- Nota para quien implemente: el script actual no cubre los escenarios "propagación private" ni "montaje de solo lectura" (siempre monta en lectura y escritura); añadirlos (p. ej. con una opción del script) es parte de este issue.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
