---
id: 0015
titulo: Validar la variante Docker-in-Docker de la CI en un runner real
epica: E0 Fundaciones
tipo: chore
tamaño: S
adrs: [ADR-0017]
depende_de: []
estado: pendiente
---

## Contexto
La Fase 0 creó `.github/workflows/ci.yml` con la etapa de integración usando el socket del runner (por defecto) y una variante `integration-dind` (servicio `docker:dind`, `DOCKER_HOST=tcp://localhost:2375`) activable por `workflow_dispatch` (`use_dind`) o la variable de repositorio `USE_DIND`. La variante pasó `actionlint`, pero **no se ha ejecutado**: en un runner hospedado por GitHub los puertos de los contenedores lanzados dentro del servicio dind pueden no ser accesibles desde `localhost`.

## Alcance
- Ejecutar el workflow manualmente con `use_dind=true` y registrar el resultado.
- Si falla por accesibilidad de puertos, probar alternativas documentadas: `--network host` en el servicio, job dentro de un contenedor con `DOCKER_HOST=tcp://docker:2375`, o `TESTCONTAINERS_HOST_OVERRIDE`; elegir la que funcione.
- Comprobar que Ryuk (limpieza de Testcontainers) funciona con la variante elegida o documentar `TESTCONTAINERS_RYUK_DISABLED`.
- Documentar en el README raíz cuándo usar cada variante.

## Fuera de alcance
- Runners autoalojados y caché de imágenes.

## Criterios de aceptación
```gherkin
Escenario: integración en verde con DinD
  Dado el workflow lanzado con use_dind=true
  Cuando se ejecuta el job integration-dind
  Entonces los tests de tests/Integration pasan y el job de socket del runner no se ejecuta

Escenario: variante por defecto intacta
  Dado un push sin use_dind ni la variable USE_DIND
  Cuando corre la CI
  Entonces se ejecuta el job integration con el socket del runner y no integration-dind

Escenario: el daemon dind no arranca
  Dado que el servicio docker:dind no llega a estar disponible
  Cuando el job espera al daemon
  Entonces falla en el paso de espera con un mensaje explícito en menos de 60 s, no por timeout del job

Escenario: puertos no accesibles
  Dado un contenedor lanzado por Testcontainers dentro de dind
  Cuando el test intenta conectarse desde el runner
  Entonces la configuración elegida lo permite, o el issue deja documentado que la variante no es viable en runners hospedados y para qué entorno sirve
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| CI | Ejecución manual de ambas variantes |

## Notas de diseño
- Si ninguna alternativa es viable en runners hospedados, la variante DinD se mantiene como documentación para runners autoalojados.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
