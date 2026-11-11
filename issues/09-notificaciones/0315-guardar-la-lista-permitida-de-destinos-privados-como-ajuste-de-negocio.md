---
id: 0315
titulo: Guardar la lista permitida de destinos privados como ajuste de negocio con un tipo nuevo en Settings
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0029, ADR-0038, ADR-0025]
depende_de: [0137, 0138, 0314]
estado: pendiente
---

## Contexto
Decisión del usuario: las direcciones privadas, locales o *loopback* de los webhooks solo se admiten si el superadmin las añade a una lista permitida, que es un ajuste de negocio. Ver [settings.md §14](../../docs/modules/settings.md#14-ampliaciones-de-e9).

## Alcance
- Tipo de ajuste `destination-list` (`[{cidr, ports, note?}]`) con validación y esquema en `GET /api/admin/settings`.
- Clave `Notifications:WebhookPrivateAllowlist` aportada por Notifications con `ISettingCatalogContribution`; siembra desde JSON en la variable de entorno.
- `INotificationsSettings` combina la configuración de §13 con una instantánea de la lista (`AllowlistSnapshot`) que se lee en cada envío.

## Fuera de alcance
- Editor en la pantalla de ajustes (0339).

## Criterios de aceptación
```gherkin
Escenario: el superadmin añade una entrada
  Dado el superadmin en su Sesión Pwa
  Cuando guarda [{cidr: "192.168.1.10/32", ports: [8443]}] con If-Match
  Entonces responde 200, se audita settings.changed con el valor anterior y el nuevo y el envío siguiente la usa

Escenario: error, rango que nunca se admite
  Cuando guarda {cidr: "169.254.0.0/16", ports: [80]} o {cidr: "0.0.0.0/0", ports: [443]}
  Entonces responde 400 invalid_setting_value con la regla cidr_not_private

Escenario: error, sin puertos
  Cuando guarda {cidr: "10.0.0.0/8", ports: []}
  Entonces responde 400 invalid_setting_value con ports_required

Escenario: permiso denegado a un admin
  Dado "marta" (admin) en su Sesión Pwa
  Cuando intenta guardar la lista
  Entonces responde 403 superadmin_required y se audita settings.access.denied

Escenario: permiso denegado al superadmin fuera de Pwa
  Dado una API key del superadmin
  Cuando intenta guardar la lista
  Entonces responde 403 interactive_session_required

Escenario: normalización
  Cuando guarda "192.168.1.77/24"
  Entonces se guarda "192.168.1.0/24"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación del tipo (tabla de casos), permisos |
| Integración | Siembra desde el entorno y lectura en caliente sin reiniciar |

## Notas de diseño
- Máximo 32 entradas; `note` ≤ 80 caracteres, saneada al mostrarla.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
