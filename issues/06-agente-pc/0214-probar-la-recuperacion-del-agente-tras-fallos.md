---
id: 0214
titulo: Probar la recuperación del agente tras cortes, caídas y estados inconsistentes
epica: E6 Agente PC
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0031, ADR-0013]
depende_de: [0199, 0201, 0203]
estado: pendiente
---

## Contexto
Riesgos de pérdida de datos y concurrencia que pidió atender el usuario: corte de luz a mitad de Ejecución o de rotación del refresh, índice corrupto o perdido, dos instancias, reloj desajustado. Ver [agente-pc.md §12 y §7.2](../../docs/modules/agente-pc.md#12-recuperación-tras-fallos).

## Alcance
- Ganchos de pausa y de muerte del proceso (`Environment.FailFast` en un punto configurable por variable de entorno solo en builds de pruebas) en cada fase: escaneo, entre lotes, durante el cierre, en mitad de un `PATCH`, tras el último `PATCH`, tras `complete`, entre recibir y guardar un refresh rotado.
- Escenarios de abajo contra el servidor en proceso (`tests/Integration/Agent`) en Linux.

## Fuera de alcance
- Lo específico de Windows (0213).

## Criterios de aceptación
```gherkin
Escenario: muerte en cada fase de la Ejecución
  Dado una Ejecución de 50 ficheros
  Cuando el proceso muere en cada uno de los puntos de la tabla y se vuelve a lanzar
  Entonces la Ejecución termina con los 50 ficheros en el servidor, sin Versiones duplicadas y sin más de una Ejecución activa del Job

Escenario: muerte entre recibir y guardar el refresh, arranque rápido
  Dado el gancho entre la respuesta del refresco y su guardado
  Cuando el proceso muere y se relanza en menos de 10 s
  Entonces el agente refresca con el refresh anterior dentro de la gracia y sigue activo

Escenario: error, muerte entre recibir y guardar el refresh, arranque tardío
  Dado el mismo gancho
  Cuando el proceso se relanza pasados 30 s
  Entonces el agente pasa a relink_required, status explica el flujo de revinculación y, tras revincular, sigue con el mismo deviceId

Escenario: estado local borrado
  Dado una copia completa y state.db borrado
  Cuando el agente arranca y ejecuta el Job
  Entonces no envía ningún borrado, todo sale unchanged en el servidor y la línea base se rehace

Escenario: dos instancias
  Dado el proceso en segundo plano en marcha
  Cuando se lanza otro run --background y un run-now --wait a la vez
  Entonces el segundo proceso espera sin tocar nada (N2), el run-now se encola y el servidor no ve ninguna reutilización del refresh

Escenario: error, disco lleno al guardar el refresh rotado (N4)
  Dado una carpeta de credencial sin espacio libre cuando llega R2
  Cuando el agente intenta guardarlo y se libera espacio 2 minutos después
  Entonces no hace ninguna otra petición mientras tanto, guarda R2 al liberarse el espacio y sigue activo sin pasar a relink_required

Escenario: salto del reloj
  Dado un Job cada hora
  Cuando el reloj de pared del entorno de pruebas salta 3 días hacia delante
  Entonces el agente abre como mucho una Ejecución por el salto

Escenario: permiso denegado tras revocar a mitad
  Dado una Ejecución en curso
  Cuando "lucia" revoca el Dispositivo en la PWA
  Entonces la siguiente petición recibe 401, el refresco invalid_grant, el agente para sin bucles y status dice revocado o pendiente de revincular
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los escenarios de arriba con procesos reales del agente y el servidor en proceso |

## Notas de diseño
- Los ganchos de muerte solo existen en compilaciones con el símbolo `DC_TEST_HOOKS` (decisión local), nunca en los paquetes.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
