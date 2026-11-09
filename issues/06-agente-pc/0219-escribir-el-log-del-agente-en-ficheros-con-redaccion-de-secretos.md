---
id: 0219
titulo: Escribir el log del agente en ficheros rotados con redacción de secretos
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0017]
depende_de: [0201]
estado: pendiente
---

## Contexto
Sale de 0201 en la revisión del PR #14 (N13). En Windows el proceso en segundo plano no tiene consola, así que hace falta un log a ficheros; en Linux la consola llega al *journal*. [Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-09: el log a ficheros sigue siendo un proveedor propio y mínimo, sin Serilog ni otras dependencias. Ver [agente-pc.md §15](../../docs/modules/agente-pc.md#15-ajustes-del-agente).

## Alcance
- Proveedor de `Microsoft.Extensions.Logging` que escribe ficheros diarios en `logs/` de la carpeta de estado, como mucho 10 MiB por fichero y 7 ficheros (propuestas locales), modo 0600 en Linux.
- Redacción de `Authorization`, `refresh_token`, `access_token`, `link_code` y metadatos tus en todo lo que escribe (mismo filtro que la consola).
- `status` muestra la ruta del log.

## Fuera de alcance
- Exportar el log al servidor (no hay).

## Criterios de aceptación
```gherkin
Escenario: rotación
  Dado un log que supera 10 MiB
  Cuando se sigue escribiendo
  Entonces se abre otro fichero y nunca hay más de 7

Escenario: secretos fuera del log
  Dado una sesión con link, refrescos y una Ejecución
  Cuando se buscan los secretos en logs/
  Entonces no aparece ninguno

Escenario: error, disco lleno
  Dado la carpeta de logs sin espacio
  Cuando el agente escribe
  Entonces el agente sigue funcionando y deja de escribir el log hasta que haya espacio

Escenario: permiso denegado a otros usuarios
  Dado los ficheros de log en Linux
  Cuando otro usuario intenta leerlos
  Entonces no puede (0600 en carpeta 0700)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Rotación y redacción con un sistema de ficheros en memoria |
| Integración | Proceso real en Linux con un recorrido completo |

## Notas de diseño
- Escritura en segundo plano con una cola acotada; si se llena, se descartan mensajes de nivel inferior a `Warning` y se anota cuántos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
