---
id: 0010
titulo: Validar el emparejamiento con un Takeout real de Google Fotos (se ejecuta en local)
epica: Spikes previos (S5 Takeout)
tipo: spike
tamaño: S
adrs: [ADR-0016]
depende_de: [0009]
estado: pendiente
---

## Contexto
El handoff pide importar un Takeout real multi-ZIP. Los datos personales no deben subirse a la nube del agente, así que **lo ejecuta el usuario en local** con el prototipo del issue 0009.

## Alcance (se ejecuta en local)
- El usuario genera un Takeout de Google Fotos (multi-ZIP) y ejecuta el prototipo sobre él, solo en modo lectura.
- Informe de cobertura: % de fotos emparejadas, ambiguas, sin JSON, JSON huérfanos, tiempo y memoria.
- Casos nuevos descubiertos: se añaden como fixtures sintéticos anonimizados al spike (sin contenido personal).
- Actualizar `docs/research/08-spike-s5-takeout.md` con los resultados y las reglas añadidas.

## Fuera de alcance
- Subir el Takeout o su contenido a ningún servicio; importador de producción.

## Criterios de aceptación
```gherkin
Escenario: Takeout real procesado
  Dado un Takeout real con varios ZIPs
  Cuando el usuario ejecuta el prototipo en modo solo lectura
  Entonces obtiene el informe de cobertura y ningún fichero original se modifica

Escenario: nuevos casos límite
  Dado ficheros que no se emparejan con las reglas existentes
  Cuando se analizan
  Entonces cada patrón nuevo se documenta con un fixture sintético anonimizado y una regla (o se marca como irresoluble)

Escenario: spike fallido o inconcluyente
  Dado que el Takeout es demasiado pequeño o no contiene casos representativos
  Cuando se redacta la conclusión
  Entonces se declara "inconcluyente" y se indica qué tipo de Takeout aporta más información
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Nuevas reglas con los fixtures anonimizados |
| Manual | Ejecución sobre el Takeout real |

## Notas de diseño
- Nunca registrar nombres de fichero personales en el informe publicado: usar contadores y patrones.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
