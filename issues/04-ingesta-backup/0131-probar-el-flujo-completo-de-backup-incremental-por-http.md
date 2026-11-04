---
id: 0131
titulo: Probar el flujo completo de backup incremental por HTTP con un agente simulado
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0017]
depende_de: [0121, 0126]
estado: pendiente
---

## Contexto
Decisión del usuario: los tests de integración de E4 usan `HttpClient` y un cliente tus de pruebas; `DeviceCloud.Client` es de E6. ADR-0017 pide probar el flujo de backup por API y tus. Este issue escribe un **agente simulado** de pruebas que sigue [protocolo-backup.md](../../docs/modules/protocolo-backup.md) de principio a fin y comprueba el incremental de ADR-0013. Sirve también de referencia ejecutable para E6 y E7.

## Alcance
- Agente simulado en `tests/Integration` (sin dependencias nuevas): árbol de ficheros en un directorio temporal, índice local en memoria, prefiltro por tamaño y `mtime`, SHA-256, lotes, cierre con reintentos ante `202`, subidas con el cliente tus de pruebas (de 0115) con 4 en paralelo, `replan` tras `460`, `complete`.
- Escenarios de extremo a extremo contra el servidor (`WebApplicationFactory` + PostgreSQL + FileSystem): primera copia, segunda sin cambios, cambios y renombrados, borrados, corte y reanudación, cuota insuficiente, borrado masivo.

## Fuera de alcance
- Agentes reales (E6, E7). Pruebas de rendimiento.

## Criterios de aceptación
```gherkin
Escenario: primera copia
  Dado un origen con 50 ficheros (uno vacío) y un Job del "Móvil" con destino la raíz del Espacio personal
  Cuando el agente simulado ejecuta el Job
  Entonces la Ejecución queda completed, existen 50 Versiones bajo "Móvil/DCIM" con los hashes del origen y la reserva está liberada

Escenario: segunda copia sin cambios
  Dado la primera copia terminada y el índice local del agente
  Cuando ejecuta otra vez el Job
  Entonces no envía ninguna entrada (prefiltro) o todas resultan unchanged, y no se crea ninguna Versión

Escenario: cambios y renombrados
  Dado 3 ficheros modificados, 1 renombrado y 2 borrados en el origen con DeleteMode propagate
  Cuando ejecuta el Job
  Entonces hay 3 Versiones nuevas, el renombrado se resuelve con link sin subir bytes, y 3 Nodos van a la papelera (los 2 borrados y la ruta antigua del renombrado)

Escenario: corte y reanudación
  Dado una copia de un fichero de 200 MiB cortada a mitad
  Cuando el agente reabre el Job
  Entonces reanuda la misma Ejecución, continúa la subida desde el offset de HEAD y la termina

Escenario: error, cuota insuficiente
  Dado "lucia" con cuota de usuario por debajo de lo que hay que subir
  Cuando el agente ejecuta el Job
  Entonces el cierre responde 507 con missingBytes, la Ejecución queda failed y no se transfirió ningún byte

Escenario: fichero que cambia
  Dado un fichero que el agente simulado modifica cada vez que lo sube
  Cuando ejecuta el Job
  Entonces tras 3 respuestas 460 la entrada queda skipped con file_changing y la Ejecución completed_with_errors

Escenario: permiso denegado, el agente no puede crear su propio Job
  Dado el agente simulado con su Sesión Device
  Cuando intenta POST /api/backup/jobs
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Flujo completo por HTTP y tus con el agente simulado |

## Notas de diseño
- El agente simulado es código de pruebas, no `DeviceCloud.Client`: E6 puede tomarlo como referencia, pero lo especifica de nuevo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
