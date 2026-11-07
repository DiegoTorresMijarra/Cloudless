---
id: 0036
titulo: Crear las pantallas de administración de usuarios en la PWA
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0003, ADR-0007, ADR-0017]
depende_de: [0027, 0033, 0035]
estado: pendiente
---

## Contexto
El panel de administración se muestra por rol (requisitos). Este issue cubre la gestión de usuarios de E1 sobre los endpoints de 0025, 0026, 0027 y 0033. Ver [identity.md §10.4](../../docs/modules/identity.md#104-administración-de-usuarios-superadmin-admin).

## Alcance
- `/admin/users`: listado con filtro por rol, estado y texto; indicador de bloqueo.
- Alta de usuario: formulario (nombre, nombre visible, rol según lo que permita el actor) y diálogo que muestra **una vez** el enlace de invitación con botón de copiar y aviso de caducidad.
- Detalle: editar nombre visible, cambiar rol (solo `superadmin`), regenerar invitación, generar enlace de restablecimiento, desbloquear, desactivar y reactivar con confirmación, recuento de Dispositivos y Tokens activos.
- Las acciones no permitidas para el actor no se muestran; si el servidor responde 403/409 se muestra el mensaje del `code`.

## Fuera de alcance
- Asignación de espacios y grupos (E3/E5). Dispositivos y Tokens de otros usuarios (0037).

## Criterios de aceptación
```gherkin
Escenario: alta con invitación
  Dado el superadmin en /admin/users
  Cuando crea "lucia" con rol user
  Entonces ve el enlace de invitación una sola vez y "lucia" aparece como pendiente de activación

Escenario: el enlace no se vuelve a mostrar
  Dado el diálogo del enlace cerrado
  Cuando se vuelve al detalle de "lucia"
  Entonces el enlace no aparece; solo se ofrece "regenerar invitación"

Escenario: un admin no ve opciones sobre admins
  Dado un admin en el detalle de otro admin
  Cuando se carga la página
  Entonces no hay botones de desactivar, restablecer ni cambiar rol

Escenario: desactivar con confirmación
  Dado el superadmin en el detalle de "lucia"
  Cuando pulsa desactivar y confirma
  Entonces "lucia" aparece como desactivada y su recuento de Dispositivos y Tokens activos es 0

Escenario: error del servidor por último superadmin
  Dado un intento que el servidor rechaza con 409 last_superadmin
  Cuando se recibe la respuesta
  Entonces se muestra "Debe quedar al menos un superadmin activo" y no cambia nada

Escenario: un user no accede
  Dado un usuario con rol user
  Cuando navega a /admin/users
  Entonces se le redirige con aviso de permiso denegado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Componentes y visibilidad de acciones por rol |
| E2E (Playwright) | Alta + aceptación de invitación de extremo a extremo, desactivación, acceso denegado de un user |

## Notas de diseño
- **Tecnología de UI** (decisión del usuario para E5, [ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS y el Angular CDK, sin librería de componentes; si [0152](../05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md) ya existe, se usan sus componentes de `shared/ui`. El alcance de este issue no cambia.
- El enlace de invitación no se guarda en el estado de la aplicación tras cerrar el diálogo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
