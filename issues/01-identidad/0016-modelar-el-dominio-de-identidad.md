---
id: 0016
titulo: Modelar el dominio de identidad con usuarios, credenciales, Dispositivos, Tokens e Invitaciones
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0007, ADR-0008]
depende_de: []
estado: pendiente
---

## Contexto
Primer issue de E1. Crea el dominio puro del módulo Identity descrito en [docs/modules/identity.md §2](../../docs/modules/identity.md#2-modelo-de-datos): agregados, objetos de valor y reglas, sin persistencia ni frameworks. El resto de la épica se apoya en él.

## Alcance
- En `DeviceCloud.Identity.Domain`: `User` (con `GlobalRole`, `UserStatus`, `SecurityStamp`, contador de fallos y bloqueo), `UserCredential` (con `CredentialKind`, hoy solo `Password`), `Invitation` (`Activation`/`PasswordReset`), `Installation`, `Device` (`DevicePlatform`), `DeviceLinkCode`, `Token` (`TokenKind`, `TokenScope` con `ScopeNodeIds` y `ScopeActions`) y el descriptor `OAuthClient` (sin persistencia propia: la fuente de verdad es el servidor de autorización vía `IIdentityProvider`; aquí solo valida redirect URIs y scopes).
- Objetos de valor con validación: `UserId`, `UserName`/`NormalizedUserName`, `DeviceId`, `TokenId`, `TokenPrefix`, `SecretHash`, `ScopeAction` (catálogo de ADR-0007).
- Reglas de §2.3 que no dependen de otros agregados: transiciones de estado del usuario, bloqueo tras 5 fallos con duración recibida como parámetro, regeneración de `SecurityStamp` (cambio de rol, desactivación y aceptación de restablecimiento; **no** en el cambio de la propia contraseña), estado derivado del Dispositivo (`Active`, `RelinkRequired` si `CredentialId` es null, `Revoked`), consumo único y caducidad de Invitaciones y Códigos, restricciones de emisión de Token (caducidad obligatoria y acotada, acciones no vacías, sin `share`, `admin` ni `token.issue`), Dispositivo revocado no reactivable.
- `UserManagementPolicy`: servicio de dominio con la tabla de verdad actor × objetivo × operación (incluida la protección del último superadmin, que recibe el recuento como parámetro).
- `PasswordPolicy` como especificación pura con las reglas NIST de [Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): NFKC, de 12 a 128 puntos de código, sin reglas de composición y sin contener el nombre de usuario. La comprobación contra la lista de contraseñas comunes la añade 0018 en `Application`.
- Errores de dominio tipados con los códigos de §5 del documento del módulo.

## Fuera de alcance
- Persistencia (0017), hashing (0018), ajustes (0019), casos de uso y API (0021 en adelante).
- Segundo factor: solo se deja `CredentialKind` extensible.

## Criterios de aceptación
```gherkin
Escenario: bloqueo al quinto fallo
  Dado un usuario Active con 4 fallos consecutivos
  Cuando se registra un quinto fallo con una duración de bloqueo de 15 minutos
  Entonces LockoutEndsAt es ahora + 15 minutos y el usuario no puede autenticarse hasta entonces

Escenario: un login correcto reinicia el contador
  Dado un usuario Active con 3 fallos
  Cuando se registra un login correcto
  Entonces el contador vuelve a 0

Escenario: permiso denegado en la política de gestión
  Dado un actor con rol admin y un usuario objetivo con rol admin
  Cuando se evalúa la operación "desactivar"
  Entonces la política devuelve user_not_manageable

Escenario: último superadmin
  Dado que solo hay un superadmin Active
  Cuando se evalúa degradarlo o desactivarlo
  Entonces la política devuelve last_superadmin

Escenario: Token con acción prohibida
  Dado una petición de Token con la acción "share", "admin" o "token.issue"
  Cuando se construye el Token
  Entonces falla con forbidden_scope_action

Escenario: Token sin caducidad o con caducidad excesiva
  Dado un máximo de 365 días
  Cuando se construye un Token sin ExpiresAt o con ExpiresAt a 400 días
  Entonces falla con expiration_required o expiration_too_long

Escenario: Invitación consumida o caducada
  Dado una Invitación ya consumida o con ExpiresAt pasado
  Cuando se intenta consumir
  Entonces falla con invitation_invalid y su estado no cambia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tablas de casos de cada regla; tabla de verdad completa de `UserManagementPolicy`; propiedades (CsCheck o FsCheck) para el bloqueo y la normalización de `UserName` |
| Arquitectura | `DeviceCloud.Identity.Domain` no depende de tipos de EF Core, ASP.NET Core ni OpenIddict (regla de tipos de ArchUnitNET) |

## Notas de diseño
- Reloj: los métodos reciben `DateTimeOffset now`; el dominio no usa `TimeProvider` directamente.
- Identificadores `uuid` v7 generados en la aplicación (`Guid.CreateVersion7`), decisión local.
- Reglas de `admin` provisionales hasta E3 ([Q19](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); varios superadmins permitidos: solo un superadmin promueve a otro, siempre queda al menos uno activo y nadie se degrada ni se desactiva a sí mismo ([Q20](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
