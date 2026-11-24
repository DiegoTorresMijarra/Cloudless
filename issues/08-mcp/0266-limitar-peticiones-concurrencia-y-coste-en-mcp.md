---
id: 0266
titulo: Limitar peticiones, concurrencia y coste en /mcp por Token o conexión
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0018]
depende_de: [0265]
estado: pendiente
---

## Contexto
Decisión del usuario: límite de peticiones por Token o conexión. Las tools de búsqueda, lectura y escritura son caras y una IA puede llamarlas en bucle. Ver [mcp.md §8](../../docs/modules/mcp.md#8-límites-y-dos). Cifras: **propuesta local**.

## Alcance
- Particiones del *rate limiter* por credencial (TokenId, o UsuarioId + ClientId para las Sesiones `OAuthClient`) y por usuario dueño, creadas solo tras autenticar.
- `Mcp:RateLimit:RequestsPerMinute` (120) y `…PerUser` (240) → `429` HTTP con `Retry-After`.
- Clase de coste «cara» (`search_files`, `read_text`, `get_metadata`, `write_file` y, desde E10 y E11, `run_export` y `run_replica`, que lanzan trabajos pesados; las registran 0384 y 0435 en esa clase): `ExpensiveCallsPerMinute` (20) y `MaxConcurrentExpensiveCalls` global (8); `MaxConcurrentCallsPerCredential` (4); `WriteFile:MaxBytesPerHourPerCredential` (256 MiB); `ToolTimeout` (30 s). Resultado de tool `rate_limited`, `busy` o `timeout` con `retryAfterSeconds`.
- Límite de `401` por dirección de origen (`Mcp:RateLimit:UnauthorizedPerMinutePerAddress`, 30): reutiliza el *rate limiter* y la partición por dirección de E1 (IPv4 completa, IPv6 /64, `ForwardedHeaders` de confianza; 0019, 0023, Q35); al superarlo, `429` con `Retry-After` antes de validar la credencial (revisión del PR #18, N14).
- Auditoría agregada `mcp.rate_limited` y métricas.
- Ajustes de configuración validados al arrancar.

## Fuera de alcance
- Límites propios de las solicitudes de aprobación (0271).

## Criterios de aceptación
```gherkin
Escenario: límite por credencial
  Dado RequestsPerMinute 5 (configuración de test) y un Token de "ana"
  Cuando hace 6 peticiones a /mcp en un minuto
  Entonces la sexta responde 429 con Retry-After y se audita mcp.rate_limited

Escenario: abrir más Sesiones no multiplica el límite
  Dado dos Sesiones OAuthClient de "ana" con el mismo cliente y RequestsPerMinute 5
  Cuando hacen 3 peticiones cada una
  Entonces la sexta en total responde 429

Escenario: límite por usuario
  Dado RequestsPerMinutePerUser 8 y tres Tokens de "ana"
  Cuando suman 9 peticiones en un minuto
  Entonces la novena responde 429

Escenario: tool cara
  Dado ExpensiveCallsPerMinute 2
  Cuando el Token llama 3 veces a search_files en un minuto
  Entonces la tercera devuelve isError true con code rate_limited y retryAfterSeconds, y las tools baratas siguen funcionando

Escenario: tiempo límite
  Dado ToolTimeout 1 s y un caso de uso de prueba que tarda 3 s
  Cuando se llama a la tool
  Entonces devuelve code timeout y el caso de uso recibe la cancelación

Escenario: presupuesto de escritura
  Dado WriteFile:MaxBytesPerHourPerCredential 20 MiB
  Cuando el Token escribe tres ficheros de 8 MiB en una hora
  Entonces el tercero devuelve rate_limited y no se guarda nada

Escenario: peticiones anónimas
  Cuando llegan 20 peticiones sin credencial desde una dirección
  Entonces todas reciben 401 y no se crea ninguna partición por credencial

Escenario: muchos 401 desde una dirección
  Dado UnauthorizedPerMinutePerAddress 30
  Cuando una dirección envía 31 peticiones con tokens inválidos en un minuto
  Entonces la 31.ª recibe 429 con Retry-After sin validar el token, y otra dirección sigue recibiendo 401
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cada límite con `TimeProvider` falso y configuración de test; particiones por conexión y por usuario |
| Unidad | Clasificación de tools por coste (todas las tools del catálogo tienen clase) |

## Notas de diseño
- Las cifras son configuración, no ajustes de negocio (como el resto de límites de peticiones, settings.md §2).
- `write_file` se cuenta por bytes decodificados antes de llamar al caso de uso.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
