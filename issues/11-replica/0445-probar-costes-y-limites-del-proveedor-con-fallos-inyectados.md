---
id: 0445
titulo: Probar los costes en peticiones y los límites del proveedor con fallos inyectados
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0044, ADR-0015, ADR-0017]
depende_de: [0411, 0423, 0424]
estado: pendiente
---

## Contexto
ADR-0015: cada proveedor tiene cuotas y límites de API; los costes de `LIST`/`HEAD` importan. Ver [replication-s3.md §14](../../docs/modules/replication-s3.md#14-fallos-reintentos-reanudación-y-costes).

## Alcance
- Presupuesto de peticiones como test: una Ejecución sin cambios hace exactamente 1 `GET` del marcador, 1 `LIST` de `c/`, 1 listado de multipartes, 0 `PUT` de Blobs, 1 `PUT` de segmento y 1 de confirmación más la verificación; una Ejecución con N Blobs nuevos pequeños hace N `PUT` más eso.
- Reconciliación: un `LIST` por cada 1000 objetos; el `LIST` de `c/` de cada sesión empieza con `start-after` y devuelve como mucho las confirmaciones nuevas.
- Verificación rotatoria: `⌈objetos vivos / VerifyRotationDays⌉` `HEAD` por Ejecución, dentro del presupuesto.
- Fallos inyectados con un *proxy* HTTP de prueba entre el adaptador y el motor local: 429 con `Retry-After`, `SlowDown`, 503 intermitente, conexiones cortadas a mitad de una parte, latencia alta, desfase de reloj.
- Una Ejecución con 10 000 Blobs y un 5 % de errores transitorios termina `Completed` sin duplicados ni subidas multiparte abiertas.

## Fuera de alcance
- Medir proveedores reales.

## Criterios de aceptación
```gherkin
Escenario: Ejecución sin cambios
  Dado un vínculo ya replicado
  Cuando se ejecuta de nuevo
  Entonces el recuento de peticiones coincide con el presupuesto

Escenario: errores transitorios
  Dado un 5 % de respuestas 503 y cortes
  Cuando se replican 10 000 Blobs
  Entonces la Ejecución termina Completed y el proveedor tiene exactamente 10 000 objetos en b/

Escenario: limitación prolongada
  Dado 429 continuos durante 40 minutos con reloj falso
  Cuando se ejecuta
  Entonces termina Interrupted(provider_throttled)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Proxy de fallos y contador de peticiones contra el motor local |

## Notas de diseño
- El *proxy* de prueba es código del propio proyecto de tests, sin herramientas nuevas **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
