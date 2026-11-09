---
id: 0218
titulo: Implementar en Linux las condiciones de energía y red y la papelera del sistema
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0017]
depende_de: [0193, 0200, 0204]
estado: pendiente
---

## Contexto
Sale de dividir 0193 en la revisión del PR #14 (N13). Decisiones del usuario: «solo Wi-Fi» = conexión no medida y «solo cargando» = enchufado, cumplidas si el sistema no da el dato; `--overwrite` mueve el fichero reemplazado a la papelera del sistema si es posible. Hasta este issue, la composición de Linux usa `Unknown` y `NotAvailable` (0201). Ver [agente-pc.md §2.4](../../docs/modules/agente-pc.md#24-adaptadores-por-plataforma).

## Alcance
- `IDeviceConditions` de Linux: `nmcli -t -f GENERAL.METERED dev show` de la conexión por defecto (`Unknown` sin NetworkManager) y `/sys/class/power_supply` (sin batería = enchufado).
- `ITrashBin` de Linux: especificación *FreeDesktop Trash* (`$XDG_DATA_HOME/Trash` o `$topdir/.Trash-$uid`) con su `.trashinfo`; `NotAvailable` si no se puede.
- Composición de ambos en el proceso en segundo plano y en el CLI.

## Fuera de alcance
- Windows (0195).

## Criterios de aceptación
```gherkin
Escenario: los adaptadores pasan las suites de contrato
  Dado el runner Linux de la CI
  Cuando se ejecutan las suites de 0191 de IDeviceConditions e ITrashBin
  Entonces pasan

Escenario: red medida
  Dado un nmcli simulado que devuelve GENERAL.METERED: yes
  Cuando un Job con wifiOnly vence
  Entonces no se abre la Ejecución

Escenario: error, sin NetworkManager
  Dado un sistema sin nmcli
  Cuando se pregunta si la red es no medida
  Entonces devuelve Unknown (la condición se considera cumplida)

Escenario: papelera al sobrescribir
  Dado un fichero del usuario en su carpeta personal
  Cuando una restauración con --overwrite lo reemplaza
  Entonces el anterior está en ~/.local/share/Trash/files con su .trashinfo

Escenario: permiso denegado en la papelera de otro sistema de ficheros
  Dado un fichero en un montaje sin permiso para crear .Trash-$uid
  Cuando se llama a MoveToTrashAsync
  Entonces devuelve NotAvailable y la restauración renombra el fichero a .dc-replaced-<fecha>
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 contra los adaptadores reales |
| Integración | `power_supply` y `nmcli` simulados (rutas e intérprete inyectables) |

## Notas de diseño
- Sin dependencias nuevas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
