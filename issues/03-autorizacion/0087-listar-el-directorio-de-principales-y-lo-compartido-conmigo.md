---
id: 0087
titulo: Listar el directorio de principales y los Nodos compartidos conmigo
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007]
depende_de: [0084]
estado: pendiente
---

## Contexto
Para compartir, quien tiene `share` necesita elegir un usuario o un grupo, y `/api/admin/users` es solo para admins. Y quien recibe acceso a una carpeta de un Espacio ajeno no ve ese Espacio en `GET /api/spaces` (exige `read` en la raíz). Este issue añade un directorio mínimo de principales ([Q59](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), propuesta por defecto) y la lista «compartido conmigo». Ver [authorization.md §10.1](../../docs/modules/authorization.md#101-acl-de-un-nodo).

## Alcance
- `SearchPrincipals` y `GET /api/directory/principals?q=&type=user|group` (sesión interactiva): usuarios no desactivados (`id`, `userName`, `displayName`) y grupos (`id`, `name`), como mucho 50, por prefijo de nombre. Usuarios con `IIdentityQueries.ListUsersAsync`.
- `ListSharedWithMe` y `GET /api/me/shared?cursor=&limit=` (sesión interactiva): Nodos con una ACE del usuario o de sus grupos que, evaluada con `IAuthorizationService`, concede `read`; con el principal de la ACE (`via`) y las acciones efectivas. Paginación con `SharedWithMePageMaxSize`. Excluye los Espacios propios.

## Fuera de alcance
- Filtrar `ListChildren` o las migas por permisos (lo decide E5: [Q55](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Pantallas (E5).

## Criterios de aceptación
```gherkin
Escenario: lo compartido con mi grupo
  Dado una ACE de "Familia" con Allow = read en "Fotos" del Espacio "Lucía" y "pablo" en "Familia"
  Cuando "pablo" llama a GET /api/me/shared
  Entonces obtiene "Fotos" con via el grupo "Familia" y actions ["read"]

Escenario: una ACE que solo deniega no aparece
  Dado una ACE de "pablo" con Deny = read en "Docs" y ninguna otra
  Cuando "pablo" llama a GET /api/me/shared
  Entonces "Docs" no aparece

Escenario: buscar principales para compartir
  Dado los usuarios "pablo" (Active) y "paula" (Deactivated) y el grupo "Primos"
  Cuando "lucia" llama a GET /api/directory/principals?q=p
  Entonces obtiene "pablo" y "Primos" y no "paula"

Escenario: permiso denegado a un Token
  Dado un Token vigente de "pablo"
  Cuando llama a GET /api/me/shared o a GET /api/directory/principals
  Entonces ambas responden 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Filtrado por `read` efectivo (también con marcas «sin herencia» que anulan la ACE), exclusión de usuarios desactivados |
| Integración | Endpoints con PostgreSQL y paginación |

## Notas de diseño
- El directorio muestra a cualquier usuario interactivo los nombres de los demás usuarios activos de la instancia; es una instancia familiar (decisión del usuario en Q59, resuelta).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
