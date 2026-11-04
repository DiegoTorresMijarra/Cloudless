---
id: 0018
titulo: Hashear contraseñas con Argon2id y aplicar la política de contraseñas
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0002]
depende_de: [0016]
estado: pendiente
---

## Contexto
El usuario ha decidido Argon2id y una política clásica: mínimo 8 caracteres con mayúsculas, minúsculas, números y símbolos, y bloqueo tras 5 fallos. Ver [identity.md §2.3 y §9](../../docs/modules/identity.md#9-seguridad). El bloqueo vive en el dominio (0016); este issue aporta el hash y la validación.

## Alcance
- Puerto `IPasswordHasher` en `Identity.Application` (`Hash`, `Verify` → `Failed | Succeeded | SucceededRehashNeeded`).
- Adaptador Argon2id en `Identity.Infrastructure` con cadena PHC y parámetros configurables (por defecto m = 64 MiB, t = 3, p = 1); sal aleatoria de 16 bytes; hash de 32 bytes.
- Verificación en tiempo constante; `SucceededRehashNeeded` si los parámetros guardados son distintos de los actuales.
- `IPasswordPolicyValidator` que aplica `PasswordPolicy` (0016) y devuelve todas las reglas incumplidas (para mostrarlas en la PWA).
- Hash ficticio precalculado para igualar tiempos cuando el usuario no existe (lo usa 0023).

## Fuera de alcance
- Comprobación contra listas de contraseñas comunes y reglas NIST ([Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
- Login y bloqueo en casos de uso (0023).

## Criterios de aceptación
```gherkin
Escenario: hash y verificación
  Dado la contraseña "Abcdef1!"
  Cuando se hashea y se verifica la misma contraseña
  Entonces el resultado es Succeeded y la cadena empieza por "$argon2id$v=19$"

Escenario: contraseña incorrecta
  Dado un hash de "Abcdef1!"
  Cuando se verifica "abcdef1!"
  Entonces el resultado es Failed

Escenario: parámetros antiguos
  Dado un hash creado con m = 19456 y los ajustes actuales m = 65536
  Cuando se verifica la contraseña correcta
  Entonces el resultado es SucceededRehashNeeded

Escenario: contraseña que no cumple la política
  Dado la contraseña "abcdefgh"
  Cuando se valida
  Entonces falla con password_policy_violation listando mayúscula, número y símbolo

Escenario: contraseña demasiado larga
  Dado una contraseña de 129 caracteres
  Cuando se valida
  Entonces falla con password_policy_violation sin calcular ningún hash

Escenario: cadena de hash corrupta
  Dado una cadena PHC mal formada
  Cuando se verifica cualquier contraseña
  Entonces el resultado es Failed y se registra un aviso sin incluir la cadena
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de casos de la política (Unicode incluido: "Ñandú1!x" cumple) |
| Aplicación/Infraestructura | Adaptador Argon2id: ida y vuelta, rehash, cadenas corruptas, sal distinta en cada hash |

## Notas de diseño
- **Dependencia nueva**: .NET 10 no incluye Argon2id; la biblioteca está pendiente de [Q21](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (propuesta por defecto: `Konscious.Security.Cryptography.Argon2`). No se añade hasta que el usuario responda.
- Parámetros por defecto: decisión local, por encima del mínimo de OWASP (19 MiB, t = 2, p = 1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
