---
id: 0441
titulo: Conectar réplicas en solo lectura o con relevo, reconectarlas y darlas de baja en la PWA
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0043, ADR-0044, ADR-0027]
depende_de: [0339, 0427, 0439]
estado: pendiente
---

## Contexto
Sale de dividir el issue de PWA de restauración, conexión y baja en la revisión del PR #23, que además añadió el modo solo lectura y la confirmación para tomar una réplica activa (U5). Ver [pwa.md §19.1 y §19.4](../../docs/modules/pwa.md#194-avisos-de-riesgo).

## Alcance
- `/replicas/connect`: conexión, test (debe encontrar el marcador), kit pegado o desde un fichero, **modo** «Solo lectura (consultar, restaurar, simulacro)» por defecto o «Tomar el relevo», confirmación de relevo si es de otra instancia y, si la réplica va por delante, la confirmación de §19.4 («otro servidor sigue escribiendo en esta réplica») con la alternativa de solo lectura; contraseña.
- Reconectar un Destino `Disabled(server_restored)`, `Disabled(remote_taken_over)` o `Disabled(secrets_unreadable)`: credenciales, kit, contraseña, la confirmación de réplica por delante si toca y el aviso de §19.4 con «Replicar ahora» por vínculo.
- Pasar un Destino de solo lectura a relevo (mismo flujo que reconectar).
- Baja: «Conservar lo remoto» (por defecto) o «Borrar lo remoto» con el nombre escrito, contraseña y el aviso de Object Lock; estado `Retiring` visible; en un Destino de solo lectura, solo «Conservar».
- La lista permitida de la réplica enlazada desde los errores de `destination_not_allowed` (editor de 0339 en su sección «Réplica»).
- axe en claro y oscuro.

## Fuera de alcance
- Restaurar (0440). Panel de salud y avisos (0442).

## Criterios de aceptación
```gherkin
Escenario: conectar en solo lectura
  Dado un servidor nuevo y el kit de una réplica activa
  Cuando el superadmin la conecta con el modo por defecto
  Entonces el Destino aparece «Solo lectura» y puede explorarlo

Escenario: tomar una réplica activa
  Dado una réplica con confirmaciones posteriores al estado local
  Cuando elige «Tomar el relevo» sin marcar la confirmación
  Entonces ve remote_ahead_not_confirmed con la fecha de la última confirmación y la opción de solo lectura

Escenario: conectar con el kit de otro servidor
  Cuando conecta con relevo una réplica de otra instancia sin marcar la confirmación de relevo
  Entonces ve foreign_replica_not_confirmed y no se conecta

Escenario: reconectar tras restaurar
  Dado un Destino Disabled(server_restored)
  Cuando lo reconecta con credenciales, kit y contraseña
  Entonces ve cuántos elementos pasarán a la papelera remota y el botón «Replicar ahora» por vínculo

Escenario: baja borrando
  Cuando elige «Borrar lo remoto» y escribe otro nombre
  Entonces no puede confirmar

Escenario: baja de un Destino en solo lectura
  Dado un Destino ReadOnly
  Cuando abre «Dar de baja»
  Entonces solo se ofrece «Conservar lo remoto»

Escenario: permiso denegado
  Dado un admin
  Cuando navega a /replicas/connect
  Entonces ve «No tienes acceso»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Flujos de conectar (dos modos), reconectar, relevo y baja; guardas de ruta |
| E2E | Lo cubre 0446 |

## Notas de diseño
- El kit pegado o subido vive solo en memoria del componente, como en 0438.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
