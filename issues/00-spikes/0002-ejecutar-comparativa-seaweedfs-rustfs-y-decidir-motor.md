---
id: 0002
titulo: Ejecutar la comparativa SeaweedFS vs RustFS y proponer el motor por defecto
epica: Spikes previos (S1 Motor S3)
tipo: spike
tamaño: M
adrs: [ADR-0005, ADR-0014]
depende_de: [0001]
estado: pendiente
---

## Contexto
Con la suite y el harness del issue 0001, se ejecuta la comparación con los criterios de ADR-0005 y se deja la decisión lista. Se ejecuta en la nube. Las cifras de la nube son relativas (mismo entorno para ambos); si el usuario quiere cifras absolutas, repite el harness en el portátil NAS.

## Alcance
- Ejecutar suite de contrato y harness contra ambos motores, al menos 3 repeticiones por prueba.
- Medir: RAM/CPU en reposo y bajo carga, throughput (grandes y pequeños), integridad tras corte simulado, facilidad de operación en Docker (arranque, actualización de imagen, backup/restauración de su metadata), y soporte SSE si se usaría para el cifrado en reposo (ADR-0014).
- Producir `docs/research/05-spike-s1-motor-s3.md` con la tabla comparativa, versiones de imagen y conclusión.
- Si la conclusión es clara: proponer el ADR que cierre ADR-0005 (por defecto, un ADR nuevo "Elegir <motor> como motor S3 por defecto" y el cambio de estado de ADR-0005 a `Aceptado`, como prevé el propio ADR-0005); fijar la etiqueta de imagen en `deploy/docker-compose.yml`.

## Fuera de alcance
- Cambiar el puerto `IBlobStore`.
- Optimización del adaptador S3 más allá de lo necesario para medir.

## Criterios de aceptación
```gherkin
Escenario: comparativa completa
  Dado el harness del issue 0001 y ambos motores operativos
  Cuando se ejecutan todas las pruebas con 3 repeticiones
  Entonces el documento de resultados incluye todas las métricas de ADR-0005 por motor, con mediana y dispersión

Escenario: decisión registrada
  Dado el documento de resultados
  Cuando hay un motor claramente preferible según los criterios
  Entonces se propone el ADR de decisión y la etiqueta de imagen queda fijada en el compose

Escenario: spike inconcluyente
  Dado que los resultados no permiten distinguir los motores, o un motor falla las pruebas de integridad de forma que no se pueda evaluar
  Cuando se redacta la conclusión
  Entonces el documento declara "inconcluyente", lista qué falta medir (p. ej. en el portátil real) y ADR-0005 permanece "Propuesto"

Escenario: motor descartado por integridad
  Dado un motor que pierde o corrompe un Blob tras el corte simulado
  Cuando se registra el resultado
  Entonces el motor queda descartado como por defecto, con la evidencia adjunta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Resultados por motor de la suite de `IBlobStore` |
| Integración | Pruebas de integridad con Testcontainers |

## Notas de diseño
- No se edita el contenido de decisión de ADR-0005 salvo el cambio de estado que él mismo prevé; el razonamiento va en el ADR nuevo.
- Pregunta abierta a confirmar con el usuario si procede: peso de cada criterio en la decisión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
