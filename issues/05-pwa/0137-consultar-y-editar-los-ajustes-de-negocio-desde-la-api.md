---
id: 0137
titulo: Consultar y editar los ajustes de negocio desde la API con validación, concurrencia y auditoría
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0029, ADR-0025, ADR-0007]
depende_de: [0025, 0136]
estado: pendiente
---

## Contexto
Decisión del usuario: solo el superadmin en Sesión `Pwa` edita los ajustes de negocio; validación por ajuste; auditoría con el valor anterior y el nuevo; la PWA muestra el origen del valor. Hay que cuidar la edición concurrente. Ver [settings.md §6, §7.2 y §9](../../docs/modules/settings.md#6-casos-de-uso).

## Alcance
- Casos de uso `ListSettings`, `UpdateSetting` y `ResetSetting` (settings.md §6) con la política «superadmin en Sesión `Pwa`» (en el endpoint y otra vez en el caso de uso).
- Endpoints `GET /api/admin/settings`, `PUT /api/admin/settings/{key}` (`If-Match` obligatorio) y `POST /api/admin/settings/{key}/reset` (settings.md §9).
- Edición serializada con `ISettingsEditLock`, relectura, comparación de `Version` y reglas entre ajustes (`ISettingRuleContribution`) evaluadas sobre la instantánea propuesta.
- Tras el commit: recarga **monótona** de la instantánea (por clave, solo si la `Version` leída es mayor que la de memoria; cambio atómico de referencia; revisión del PR #12, N12), `SettingChanged` y auditoría `settings.changed` / `settings.reset` con `Details = {key, oldValue, newValue, oldSource}`; `settings.access.denied` en los `403`.
- Código común `403 superadmin_required` para los endpoints solo de superadmin de E5.

## Fuera de alcance
- Catálogo real de los módulos (0138). Pantalla (0167).

## Criterios de aceptación
```gherkin
Escenario: el superadmin edita un ajuste
  Dado el superadmin en Sesión Pwa y "Test:Limit" = 20 con Version 3
  Cuando llama a PUT /api/admin/settings/Test:Limit con {value: 40} e If-Match "3"
  Entonces responde 200 con version 4, la fila queda con Source = Edited y su usuario, ISettingsReader devuelve 40 sin reiniciar y se audita settings.changed con oldValue 20 y newValue 40

Escenario: error, valor fuera de rango
  Dado el superadmin
  Cuando envía {value: 0}
  Entonces responde 400 invalid_setting_value con la regla incumplida y nada cambia

Escenario: error, edición concurrente con versión antigua
  Dado dos pestañas del superadmin con "Test:Limit" en Version 4
  Cuando la primera guarda 50 y después la segunda guarda 60 con If-Match "4"
  Entonces la segunda recibe 412 setting_version_mismatch con el valor actual 50

Escenario: reglas entre ajustes con ediciones simultáneas
  Dado un catálogo de prueba con la regla "Test:Patch ≤ Test:File" y valores 10 y 100
  Cuando a la vez se edita Test:Patch a 90 y Test:File a 50
  Entonces solo una de las dos se aplica y la otra responde 400 invalid_setting_value; la combinación final cumple la regla

Escenario: dos recargas concurrentes no dejan un valor antiguo
  Dado dos ediciones seguidas de "Test:Limit" (versión 5 y versión 6) cuyas recargas de la instantánea se retrasan con un gancho de prueba para que la de la versión 5 termine la última
  Cuando terminan las dos
  Entonces ISettingsReader devuelve el valor de la versión 6

Escenario: volver al valor del entorno
  Dado "Test:Limit" editado a 40 y Test__Limit=20 en la configuración
  Cuando el superadmin llama a POST /api/admin/settings/Test:Limit/reset con su If-Match
  Entonces el valor es 20 con Source = Environment y se audita settings.reset

Escenario: clave de infraestructura o desconocida
  Dado el superadmin
  Cuando llama a PUT /api/admin/settings/ConnectionStrings:Default
  Entonces responde 404 setting_not_found

Escenario: permiso denegado a un admin y a un Token del superadmin
  Dado un admin en Sesión Pwa y un Token del superadmin
  Cuando cada uno llama a PUT /api/admin/settings/Test:Limit
  Entonces el admin recibe 403 superadmin_required, el Token 403 interactive_session_required, nada cambia y se audita settings.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada caso de uso con fakes: camino feliz, cada código de error, permisos (superadmin, admin, user, Token, Sesión `OAuthClient`), auditoría con valor anterior y nuevo |
| Integración | Endpoints con PostgreSQL; `If-Match` ausente (`428`), antiguo (`412`) y correcto; dos ediciones concurrentes de ajustes relacionados; propagación en caliente a un consumidor de prueba |

## Notas de diseño
- La clave va en la ruta; el `:` se admite codificado o sin codificar (decisión local).
- Las ediciones son raras: un bloqueo consultivo global de edición es suficiente (settings.md §7.2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
