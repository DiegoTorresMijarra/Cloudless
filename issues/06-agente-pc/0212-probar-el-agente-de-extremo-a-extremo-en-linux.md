---
id: 0212
titulo: Probar el agente de extremo a extremo en Linux contra el servidor en contenedor
epica: E6 Agente PC
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0031, ADR-0032]
depende_de: [0012, 0202, 0205, 0206]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: integración de extremo a extremo en **Linux en CI** contra el servidor en contenedor (Testcontainers). ADR-0017: «Agentes: motor de backup contra servidor en contenedor». Ver [agente-pc.md §16](../../docs/modules/agente-pc.md#16-estrategia-de-tests-adr-0017).

## Alcance
- Proyecto `tests/Agent.E2E` (xUnit + Testcontainers): PostgreSQL, la imagen del servidor (Dockerfile de 0012) con FileSystem, y el agente real (host, CLI, adaptadores de Linux) en directorios temporales con `XDG_*` propios.
- Escenarios de abajo, con los datos creados por la API (usuario, código de vinculación, Jobs desde una Sesión `Pwa` de pruebas).
- Job `agent-e2e` en la CI (Linux) tras la integración.

## Fuera de alcance
- Windows (0213). Fallos y seguridad específicos (0214, 0215).

## Criterios de aceptación
```gherkin
Escenario: primera copia e incremental
  Dado "lucia" con un Job "Docs" (propagate, cada 15 min) sobre una carpeta con 200 ficheros
  Cuando vincula el agente con link, ejecuta run-now --wait y después cambia 3 ficheros y añade 2
  Entonces la primera Ejecución sube 200 y la segunda solo 5, y el árbol del servidor coincide con la carpeta

Escenario: borrados y borrado masivo
  Dado la copia anterior
  Cuando borra 2 ficheros y ejecuta run-now --wait, y después borra 150 y vuelve a ejecutarlo
  Entonces los 2 primeros van a la papelera y los 150 quedan pendientes de confirmación en el servidor

Escenario: extraíble desmontado
  Dado un origen en un directorio que el test desmonta (renombra la raíz) tras la primera copia
  Cuando ejecuta run-now --wait
  Entonces el servidor no recibe borrados de ese origen y el informe trae client_source_not_found

Escenario: restaurar
  Dado la copia anterior y una Versión antigua de un fichero
  Cuando ejecuta restore Docs --to ./r y restore Docs/a.txt --version <antigua> --to ./r2
  Entonces ./r coincide con la carpeta y ./r2/a.txt con la Versión antigua

Escenario: error, relink_required
  Dado que "lucia" fuerza la revinculación del Dispositivo en la PWA
  Cuando el agente intenta su siguiente Ejecución
  Entonces status dice que hay que revincular y, tras link con un código de revinculación, el agente sigue con el mismo deviceId y su índice

Escenario: error, protocolo no admitido
  Dado el servidor arrancado con la versión mínima del protocolo en 2 (configuración de pruebas)
  Cuando el agente consulta
  Entonces deja de sincronizar y status muestra el aviso de actualizar

Escenario: permiso denegado, el usuario pierde backup.manage
  Dado un Job hacia un Espacio compartido donde "lucia" pierde backup.manage
  Cuando el agente intenta ejecutarlo
  Entonces no lo ejecuta (job_not_authorized) y los demás Jobs siguen
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Los escenarios de arriba en la CI de Linux |

## Notas de diseño
- El test ejecuta el binario publicado (`dotnet publish -r linux-x64`) para probar también la publicación autocontenida.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
