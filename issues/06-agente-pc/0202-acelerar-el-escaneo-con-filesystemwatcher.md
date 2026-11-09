---
id: 0202
titulo: Acelerar el escaneo con FileSystemWatcher sin dejar de usar el escaneo como fuente de verdad
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0013]
depende_de: [0201]
estado: pendiente
---

## Contexto
ADR-0031 (como ADR-0011): el escaneo es la fuente de verdad y `FileSystemWatcher` solo un acelerador. Ver [agente-pc.md §4.11](../../docs/modules/agente-pc.md#411-filesystemwatcher-como-acelerador).

## Alcance
- `IChangeWatcher` en el proceso en segundo plano: directorios sucios por origen, marca de desbordamiento o error.
- Escaneo parcial (solo los directorios sucios) si el observador estuvo vivo sin desbordarse desde el último escaneo completo y este tiene menos de `FullScanMaxAge`; en otro caso, completo.
- Un escaneo parcial no fija la línea base ni produce borrados fuera de los directorios sucios listados enteros.
- El observador no dispara Ejecuciones.

## Fuera de alcance
- La pauta (0200).

## Criterios de aceptación
```gherkin
Escenario: escaneo parcial
  Dado un origen de 10 000 ficheros escaneado entero hace 1 h y el observador vivo
  Cuando cambia un fichero de la carpeta "a/b" y vence el Job
  Entonces solo se lista "a/b" y el fichero cambiado es el único candidato

Escenario: desbordamiento
  Dado el observador con su búfer desbordado
  Cuando vence el Job
  Entonces el escaneo es completo

Escenario: más de FullScanMaxAge
  Dado el último escaneo completo de hace 25 h
  Cuando vence el Job
  Entonces el escaneo es completo aunque no haya directorios sucios

Escenario: error, borrado en un directorio no sucio
  Dado un borrado en una carpeta que el observador no vio (evento perdido) y un escaneo parcial
  Cuando se prepara la Ejecución
  Entonces ese borrado no se informa en este escaneo y sí en el siguiente escaneo completo

Escenario: permiso denegado al observar
  Dado una subcarpeta que el usuario no puede leer
  Cuando se crea el observador del origen
  Entonces el observador se marca con error y el escaneo de ese origen es completo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Decisión parcial o completa con un `IChangeWatcher` falso |
| Integración | Observador real en Linux sobre un directorio temporal |

## Notas de diseño
- `FullScanMaxAge` = 24 h (propuesta local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
