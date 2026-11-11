---
id: 0331
titulo: Generar, proteger, publicar y rotar las claves VAPID de Web Push
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0038, ADR-0020, ADR-0025]
depende_de: [0022, 0137, 0313]
estado: pendiente
---

## Contexto
Web Push con VAPID (ADR-0020): el servidor firma cada envío con una clave P-256. Ver [notifications.md §8.4](../../docs/modules/notifications.md#84-web-push).

## Alcance
- Generación de una clave `Active` al arrancar si no hay; privada protegida con Data Protection.
- `GET /api/notifications/web-push/key` (Sesión `Pwa`) → `{publicKey, keyId}` en base64url.
- `POST /api/admin/notifications/vapid/rotate {confirm: true}` (superadmin en `Pwa`): nueva `Active`, anterior `Retiring`; auditoría `notifications.vapid.rotated`.
- `RetireVapidKeys` diario: pasa a `Retired` las `Retiring` de más de 30 días y borra sus suscripciones.
- Clave ilegible (anillo perdido): se genera otra y las suscripciones antiguas se tratan como de una clave retirada.

## Fuera de alcance
- Suscripciones (0332) y envío (0333).

## Criterios de aceptación
```gherkin
Escenario: primera clave
  Dado una instalación sin claves
  Cuando arranca el Host
  Entonces hay una clave Active y GET /web-push/key devuelve una clave pública P-256 de 65 bytes

Escenario: rotación
  Cuando el superadmin rota con confirm true
  Entonces hay una Active nueva, la anterior Retiring y se audita

Escenario: permiso denegado
  Dado "marta" (admin) o una API key del superadmin
  Cuando pide rotar
  Entonces responde 403 superadmin_required o 403 interactive_session_required

Escenario: error, sin confirmación
  Cuando el superadmin rota sin confirm
  Entonces responde 400 confirmation_required

Escenario: la privada no sale nunca
  Cuando se consultan la API, los logs y la auditoría
  Entonces no aparece la clave privada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Generación, rotación, retirada, permisos |
| Integración | Protección con el anillo en PostgreSQL y reinicio |

## Notas de diseño
- `ECDsa` P-256 de .NET; sin dependencias.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
