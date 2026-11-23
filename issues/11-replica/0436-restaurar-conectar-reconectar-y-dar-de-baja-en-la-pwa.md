---
id: 0436
titulo: Restaurar desde la réplica, conectar una réplica existente, reconectar y dar de baja en la PWA
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0043, ADR-0044]
depende_de: [0339, 0424, 0426, 0435]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar Nodos sueltos desde la PWA a un Espacio desde la réplica. Además, lo que la reconexión, la conexión y la baja exigen en la PWA. Ver [pwa.md §19.1 y §19.4](../../docs/modules/pwa.md#191-rutas-nuevas).

## Alcance
- `/replicas/:targetId/browse`: explorador con estado frente al servidor y fecha de purga remota, Versiones de un fichero, selección y «Restaurar en…» con el selector de carpeta; `/replicas/restores/:jobId` con progreso, informe e incidencias, y cancelar.
- `/replicas/connect`: conexión, test (debe encontrar el marcador), kit pegado o desde un fichero, confirmación de relevo si es de otra instancia, contraseña.
- Reconectar un Destino `Disabled(server_restored)` o `Disabled(remote_taken_over)`: credenciales, kit, contraseña, y el aviso de §19.4 con «Replicar ahora» por vínculo.
- Baja: «Conservar lo remoto» (por defecto) o «Borrar lo remoto» con el nombre escrito, contraseña y el aviso de Object Lock; estado `Retiring` visible.
- La lista permitida de la réplica enlazada desde los errores de `destination_not_allowed` (editor de 0339 en su sección «Réplica»).

## Fuera de alcance
- Panel de salud y avisos (0437).

## Criterios de aceptación
```gherkin
Escenario: restaurar una carpeta
  Dado una carpeta borrada en el servidor que sigue en la réplica
  Cuando el superadmin la selecciona y la restaura en /Familia
  Entonces ve el trabajo en curso y al final su informe con los ficheros restaurados

Escenario: cuota insuficiente
  Cuando la restauración no cabe en la cuota del destino
  Entonces ve «No hay cuota suficiente» antes de empezar

Escenario: conectar con el kit de otro servidor
  Cuando conecta una réplica de otra instancia sin marcar la confirmación de relevo
  Entonces ve foreign_replica_not_confirmed y no se conecta

Escenario: reconectar tras restaurar
  Dado un Destino Disabled(server_restored)
  Cuando lo reconecta con credenciales, kit y contraseña
  Entonces ve cuántos elementos pasarán a la papelera remota y el botón «Replicar ahora» por vínculo

Escenario: baja borrando
  Cuando elige «Borrar lo remoto» y escribe otro nombre
  Entonces no puede confirmar

Escenario: permiso denegado
  Dado un admin
  Cuando navega a /replicas/:targetId/browse
  Entonces ve «No tienes acceso»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Explorador, selección, flujos de conectar, reconectar y baja |
| E2E | Lo cubre 0440 |

## Notas de diseño
- Restaurar desde la réplica solo el superadmin ([Q132](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), provisional).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
