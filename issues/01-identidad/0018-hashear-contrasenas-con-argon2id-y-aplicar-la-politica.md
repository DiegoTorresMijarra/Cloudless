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
El usuario ha decidido Argon2id y, en [Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta), una política de contraseñas según NIST SP 800-63B: mínimo **12** caracteres, máximo de al menos 64, **sin reglas de composición**, espacios y Unicode permitidos (normalizado NFKC), comprobación contra una **lista local** de contraseñas comunes incluida en la imagen (sin llamadas externas) y contra el nombre de usuario. El bloqueo tras 5 fallos (y por dirección en el perfil Internet, Q32) no cambia. Ver [identity.md §2.3 y §9](../../docs/modules/identity.md#9-seguridad). El bloqueo vive en el dominio (0016); este issue aporta el hash y la validación.

## Alcance
- Puerto `IPasswordHasher` en `Identity.Application` (`Hash`, `Verify` → `Failed | Succeeded | SucceededRehashNeeded`).
- Adaptador Argon2id en `Identity.Infrastructure` con `Konscious.Security.Cryptography.Argon2` (dependencia aprobada en [Q21](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta), cadena PHC y parámetros configurables (por defecto m = 64 MiB, t = 3, p = 1); sal aleatoria de 16 bytes; hash de 32 bytes. Se hashea la contraseña normalizada a NFKC en UTF-8.
- Verificación en tiempo constante; `SucceededRehashNeeded` si los parámetros guardados son distintos de los actuales.
- `PasswordPolicy` (0016) completada con la regla de §2.3: normalización NFKC, longitud de 12 a 128 puntos de código, sin reglas de composición, sin caracteres de control, rechazo si la contraseña está en la lista común o contiene el nombre de usuario (sin distinguir mayúsculas).
- Motivos de `password_policy_violation` (lista `reasons`, [identity.md §2.3](../../docs/modules/identity.md)): `too_short`, `too_long` (rechazada antes de calcular ningún hash), `contains_control_characters`, `common_password` y `contains_username`; puede haber varios a la vez.
- Puerto `ICommonPasswordList` en `Identity.Application` y adaptador en `Identity.Infrastructure` que carga la lista desde un recurso del ensamblado (incluido en la imagen) en un conjunto en memoria, una sola vez.
- `IPasswordPolicyValidator` que aplica la política y devuelve todas las reglas incumplidas (`too_short`, `too_long`, `invalid_character`, `common_password`, `contains_username`) para mostrarlas en la PWA.
- Hash ficticio precalculado para igualar tiempos cuando el usuario no existe (lo usa 0023).

## Fuera de alcance
- Comprobación contra servicios externos de contraseñas filtradas (decisión del usuario: solo lista local).
- Login y bloqueo en casos de uso (0023).

## Criterios de aceptación
```gherkin
Escenario: hash y verificación
  Dado la contraseña "caballo grapa batería"
  Cuando se hashea y se verifica la misma contraseña
  Entonces el resultado es Succeeded y la cadena empieza por "$argon2id$v=19$"

Escenario: contraseña incorrecta
  Dado un hash de "caballo grapa batería"
  Cuando se verifica "Caballo grapa batería"
  Entonces el resultado es Failed

Escenario: normalización NFKC
  Dado un hash de una contraseña escrita con caracteres compuestos
  Cuando se verifica la misma contraseña escrita con caracteres descompuestos
  Entonces el resultado es Succeeded

Escenario: parámetros antiguos
  Dado un hash creado con m = 19456 y los ajustes actuales m = 65536
  Cuando se verifica la contraseña correcta
  Entonces el resultado es SucceededRehashNeeded

Escenario: contraseña demasiado corta
  Dado la contraseña "abcdefghijk" de 11 caracteres
  Cuando se valida
  Entonces falla con password_policy_violation listando too_short

Escenario: sin reglas de composición
  Dado la contraseña "solo minusculas y espacios" para el usuario "diego"
  Cuando se valida
  Entonces se acepta aunque no tenga mayúsculas, números ni símbolos

Escenario: contraseña común
  Dado una contraseña de 12 caracteres incluida en la lista local de contraseñas comunes
  Cuando se valida
  Entonces falla con password_policy_violation listando common_password, también si cambian las mayúsculas

Escenario: contiene el nombre de usuario
  Dado el usuario "diego" y la contraseña "mi-clave-de-DIEGO-2026"
  Cuando se valida
  Entonces falla con password_policy_violation listando contains_username

Escenario: contraseña demasiado larga
  Dado una contraseña de 129 caracteres
  Cuando se valida
  Entonces falla con password_policy_violation listando too_long sin calcular ningún hash

Escenario: caracteres de control
  Cuando se valida una contraseña de 14 caracteres con un salto de línea
  Entonces falla con password_policy_violation listando contains_control_characters

Escenario: varios motivos a la vez
  Cuando se valida «juan» para el usuario «juan»
  Entonces falla con password_policy_violation listando too_short y contains_username

Escenario: cadena de hash corrupta
  Dado una cadena PHC mal formada
  Cuando se verifica cualquier contraseña
  Entonces el resultado es Failed y se registra un aviso sin incluir la cadena
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de casos de la política: longitud en puntos de código tras NFKC (emojis, letras combinadas), espacios y Unicode admitidos, controles rechazados, lista común con un fake, nombre de usuario con otras mayúsculas |
| Aplicación/Infraestructura | Adaptador Argon2id: ida y vuelta, rehash, cadenas corruptas, sal distinta en cada hash; adaptador de la lista: carga del recurso y búsqueda sin distinguir mayúsculas |

## Notas de diseño
- **Dependencias**: `Konscious.Security.Cryptography.Argon2` aprobada (Q21). El fichero de la lista común es un recurso de datos: las 100 000 contraseñas más comunes de SecLists, licencia MIT (decisión del usuario en [Q66](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Los tests unitarios usan una lista mínima de fixtures; los de integración, la lista real.
- Parámetros de Argon2id: decisión del usuario (Q21), por encima del mínimo de OWASP (19 MiB, t = 2, p = 1).
- Máximo de 128 puntos de código: decisión local (el usuario exige al menos 64; 128 acota el coste de Argon2id). Las cifras no son configurables (decisión local).
- «Contiene el nombre de usuario» y la comparación sin distinguir mayúsculas: decisión local.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
