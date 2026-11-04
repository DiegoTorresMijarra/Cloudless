---
id: 0071
titulo: Verificar que todas las mutaciones y denegaciones de Storage quedan auditadas
epica: E2 Almacenamiento
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0017]
depende_de: [0054, 0058, 0066, 0068, 0069]
estado: pendiente
---

## Contexto
La arquitectura §4 exige auditar todas las mutaciones y ADR-0007 que el superadmin quede siempre auditado. Cada issue de E2 audita lo suyo; este issue comprueba la cobertura de conjunto y que no se filtra contenido. Ver [storage.md §7.2](../../docs/modules/storage.md#72-catálogo-de-auditoría-de-e2).

## Alcance
- Test de integración que recorre todos los endpoints mutadores de §9 y las fachadas de §3.3 y comprueba que cada uno escribe su acción del catálogo de §7.2 con principal, `NodeId` (si aplica) y resultado.
- Test que, para cada endpoint, provoca un `403` y comprueba `storage.access.denied`.
- Test de lectura del superadmin en un Espacio ajeno → `storage.superadmin.access`.
- Comprobación de que ningún `Details` contiene contenido de ficheros, rutas locales del Dispositivo ni secretos.
- Test de arquitectura: toda constante de `StorageAuditActions` se usa en algún caso de uso (sin acciones huérfanas).

## Fuera de alcance
- Consulta y retención de la auditoría (E3).

## Criterios de aceptación
```gherkin
Escenario: cada mutación se audita
  Dado la lista de endpoints mutadores de storage.md §9
  Cuando se invoca cada uno con éxito
  Entonces existe exactamente una entrada de auditoría con la acción del catálogo correspondiente

Escenario: cada denegación se audita
  Dado un principal sin permiso
  Cuando invoca cada endpoint protegido
  Entonces recibe 403 y existe una entrada storage.access.denied con la acción intentada

Escenario: superadmin en Espacio ajeno
  Dado el superadmin
  Cuando descarga un fichero del Espacio de "lucia"
  Entonces existe una entrada storage.superadmin.access

Escenario: sin datos sensibles
  Dado todas las entradas generadas por los escenarios anteriores
  Cuando se inspeccionan sus Details
  Entonces ninguna contiene contenido de ficheros, rutas locales del Dispositivo ni secretos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Recorrido de endpoints y fachadas con PostgreSQL |
| Arquitectura | Constantes de auditoría sin usar |

## Notas de diseño
- `storage.version.created` se audita una vez por Versión, también en backups grandes (decisión del usuario en [Q43](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Agregarla por Ejecución solo se hará si las mediciones de volumen lo exigen (E3/E4); no es parte de este issue.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
