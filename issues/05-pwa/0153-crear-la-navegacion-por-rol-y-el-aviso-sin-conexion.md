---
id: 0153
titulo: Crear la navegación por rol y el aviso sin conexión
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0027, ADR-0007]
depende_de: [0152]
estado: pendiente
---

## Contexto
El panel de administración se muestra por rol desde cualquier dispositivo (requisitos); la PWA es responsive y pensada primero para el móvil, y sin conexión muestra «sin conexión» ([ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)). Ver [pwa.md §3 y §10.1](../../docs/modules/pwa.md#3-rutas-y-pantallas-por-rol).

## Alcance
- Armazón de navegación: barra lateral en pantallas anchas y barra inferior en el móvil (Archivos, Dispositivos, Cuenta y, según el rol, Administración); menú de administración con las entradas del rol de `GET /api/me` (usuarios, grupos, Espacios y cuotas, auditoría para `admin` y `superadmin`; ajustes, salud y clientes OAuth solo para `superadmin`).
- *Guards* de las rutas `/admin/*` por rol; `/` redirige a `/files`.
- Indicador de conexión (`navigator.onLine` y errores sin respuesta) con banda «Sin conexión» y acciones que necesitan red desactivadas; servicio `ConnectivityService` que usa la cola de subidas (0158).

## Fuera de alcance
- Las pantallas de cada entrada (0154 y siguientes; E1 y E3 para usuarios, grupos y clientes).

## Criterios de aceptación
```gherkin
Escenario: menú del superadmin
  Dado el superadmin con sesión
  Cuando abre la PWA en escritorio
  Entonces la barra lateral muestra Archivos, Dispositivos, Cuenta y Administración con Usuarios, Grupos, Espacios, Cuotas, Auditoría, Ajustes, Salud y Clientes OAuth

Escenario: menú de un admin en el móvil
  Dado "marta" (admin) con sesión y viewport móvil
  Cuando abre la PWA
  Entonces la barra inferior incluye Administración y su menú no muestra Ajustes, Salud ni Clientes OAuth

Escenario: permiso denegado a un user
  Dado "pablo" con rol user
  Cuando navega a /admin/settings
  Entonces vuelve a /files con el aviso "No tienes permiso para ver esta página"

Escenario: error, sin conexión
  Dado la PWA abierta y ya cargada
  Cuando Playwright pone el contexto sin conexión y el usuario navega a otra entrada del menú
  Entonces aparece la banda "Sin conexión" (el armazón sigue disponible desde el service worker), ConnectivityService informa de desconexión y al recuperar la conexión la banda desaparece

Escenario: accesibilidad de la navegación
  Dado cualquier rol
  Cuando se recorre la navegación con el teclado
  Entonces todas las entradas son alcanzables con foco visible y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | *Guards* y menú por rol; servicio de conexión |
| E2E (Playwright) | Los escenarios en escritorio y móvil |

## Notas de diseño
- El menú es una ayuda: el servidor deniega igualmente (`403`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
