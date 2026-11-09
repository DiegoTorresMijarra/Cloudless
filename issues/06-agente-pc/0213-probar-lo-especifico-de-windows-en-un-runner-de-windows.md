---
id: 0213
titulo: Probar lo específico de Windows en un runner de Windows con un servidor falso
epica: E6 Agente PC
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0031]
depende_de: [0194, 0195, 0207]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: en un **runner de Windows**, los tests de lo específico (DPAPI, rutas, tarea programada, ficheros bloqueados) con un servidor falso. Ver [agente-pc.md §16](../../docs/modules/agente-pc.md#16-estrategia-de-tests-adr-0017).

## Alcance
- Job `windows` en la CI (`windows-latest`): suites de contrato de los adaptadores de Windows (categoría `Windows`) y proyecto `tests/Agent.Windows`.
- Servidor falso en proceso (Kestrel con las respuestas del protocolo grabadas o un `WebApplicationFactory` sin PostgreSQL) para el motor de extremo a extremo en Windows.
- Usuario local estándar creado por el *workflow* para instalar el MSI sin elevación y para la prueba de DPAPI entre usuarios.

## Fuera de alcance
- E2E contra el servidor real (0212, Linux).

## Criterios de aceptación
```gherkin
Escenario: DPAPI por usuario
  Dado la credencial guardada por el usuario estándar del runner
  Cuando otro usuario la intenta leer
  Entonces no puede descifrarla

Escenario: rutas largas y junctions en una Ejecución
  Dado un origen con un fichero a 300 caracteres y una junction a C:\Windows
  Cuando el agente hace una Ejecución contra el servidor falso
  Entonces el fichero largo se envía con su ruta relativa con "/" y la junction se anota client_symlink_skipped

Escenario: fichero bloqueado y reintento
  Dado un fichero abierto en exclusiva por otro proceso
  Cuando se ejecuta el backup y después se libera el fichero y se repite
  Entonces la primera vez se anota client_file_locked y la segunda se sube

Escenario: tarea programada sin administrador
  Dado el MSI instalado por el usuario estándar
  Cuando se consulta el Programador de tareas (o HKCU Run, según Q96, confirmada: nunca se pide administrador)
  Entonces existe la entrada del agente de ese usuario, oculta y al iniciar sesión

Escenario: error, unidad de red
  Dado un origen en la letra Z: asignada con net use a \\localhost\c$\datos (y, por defensa, un origen \\localhost\c$\datos guardado antes de que el servidor rechazara las rutas UNC, Q100)
  Cuando se ejecuta el backup
  Entonces se anota client_source_unsupported y no se envían borrados

Escenario: permiso denegado como administrador elevado
  Dado el agente lanzado desde una consola elevada sin --allow-privileged
  Cuando arranca
  Entonces se niega a arrancar

Escenario: error, junction en el destino de la restauración (0204, N9)
  Dado una junction "Docs" dentro de la carpeta destino que apunta a C:\Windows
  Cuando se restaura "Docs" en esa carpeta
  Entonces ningún fichero se escribe bajo C:\Windows y los elementos se anotan reparse_point_in_path

Escenario: junction creada durante la restauración (N9)
  Dado una restauración de "Docs" en curso con el manejador de destino\Docs abierto
  Cuando otro proceso intenta sustituir destino\Docs por una junction
  Entonces la sustitución falla mientras el manejador está abierto o los ficheros siguen escribiéndose en la carpeta original, nunca en el destino de la junction

Escenario: restaurar con nombres de Linux
  Dado una Versión cuyo nombre es "a:b?.txt" en el servidor falso
  Cuando se restaura
  Entonces se escribe "a_b_.txt" dentro del destino
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 contra los adaptadores de Windows |
| Integración | Motor y CLI en Windows contra el servidor falso; MSI en silencio |

## Notas de diseño
- El job de Windows no usa Docker (los runners de Windows no tienen contenedores Linux).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
