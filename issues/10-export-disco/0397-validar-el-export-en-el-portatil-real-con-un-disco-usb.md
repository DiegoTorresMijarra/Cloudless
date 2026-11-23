---
id: 0397
titulo: Validar el export y la reconstrucción en el portátil real con un disco USB (se ejecuta en local)
epica: E10 Export a disco externo
tipo: test
tamaño: S
adrs: [ADR-0019, ADR-0042, ADR-0018]
depende_de: [0008, 0373, 0394]
estado: pendiente
---

## Contexto
Lo que la nube no puede probar: disco USB real en el servidor (S4) y en un PC. **Lo ejecuta el usuario**; el agente prepara la lista de comprobación en `docs/setup/disco-externo.md` (que crea 0008) y `docs/setup/recuperacion-desde-export.md` (0373).

## Alcance
1. Servidor: conectar un USB exFAT y otro ext4, registrarlos, export completo con volcado «al conectar», extraer a mitad, reconectar, disco casi lleno, marcador copiado a un tercer USB.
2. PC Windows y Linux: registrar un USB, export programado, extraer a mitad, nombres hostiles, abrir el disco en el otro sistema operativo.
3. Reconstrucción: servidor nuevo en otra máquina (o una carpeta limpia) desde el USB con volcado.
4. Rellenar la tabla de resultados (tiempos, velocidad, uso de CPU de los backups durante un export grande) y abrir preguntas en el handoff si algo no cuadra.

## Fuera de alcance
- Automatizar estas pruebas.

## Criterios de aceptación
```gherkin
Escenario: export real en el servidor
  Dado el portátil NAS con el procedimiento de S4
  Cuando se conecta el USB registrado
  Entonces empieza el export y el árbol se abre en un PC Windows

Escenario: reconstrucción real
  Cuando se sigue recovery-kit.txt en una máquina limpia
  Entonces el servidor reconstruido tiene los usuarios, los ficheros y sus Versiones

Escenario: permiso denegado, marcador copiado
  Cuando se conecta un USB con una copia del marcador
  Entonces no se exporta nada y el panel de salud lo muestra

Escenario: spike fallido o inconcluyente
  Dado que el USB no aparece en el contenedor tras seguir el procedimiento de S4
  Cuando se redacta el resultado
  Entonces se marca inconcluyente y se añade una pregunta abierta sin editar ADR-0019
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Manual | La lista de comprobación en el hardware real |

## Notas de diseño
- Como 0008 y 0299, en los issues manuales el escenario de permiso denegado se complementa con el de prueba inconcluyente.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
