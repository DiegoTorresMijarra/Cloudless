---
id: 0338
titulo: Configurar en la PWA las preferencias por tipo y los canales, con el secreto del webhook mostrado una vez
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0038]
depende_de: [0329, 0336]
estado: pendiente
---

## Contexto
Decisión del usuario: canales configurables por usuario y por tipo de evento; webhooks ntfy y JSON firmado. Ver [pwa.md §17.1 y §17.4](../../docs/modules/pwa.md#174-webhooks).

## Alcance
- `/account/notifications`: tipos con interruptor (obligatorios fijos; `system.*` solo para el superadmin, en una sección «Avisos del sistema»); lista de canales con estado, último envío, último fallo y motivo de desactivación.
- Por canal: nombre, tipos, «Ocultar nombres», «Probar», «Reactivar», «Borrar», con `If-Match` (412 → recarga conservando lo elegido).
- Alta de webhook (ntfy o JSON firmado) con mensajes de error de §17.6; panel del secreto una vez con instrucciones de verificación; «Rotar secreto».
- La URL guardada solo como `displayUrl`.
- «Ocultar nombres» marcado por defecto en los webhooks a destinos públicos y desmarcado en los de la lista permitida (decisión del usuario U2, 2026-11-14).

## Fuera de alcance
- Web Push (0337), canal del móvil (0341), lista permitida (0339).

## Criterios de aceptación
```gherkin
Escenario: alta de un JSON firmado
  Cuando "ana" da de alta un webhook JSON
  Entonces ve el secreto una vez con «Copiar» y las instrucciones; al cerrar el panel desaparece y no está en el store

Escenario: destino privado
  Cuando la API responde 400 webhook_destination_not_allowed con private_address_not_allowlisted
  Entonces el campo muestra «Esa dirección es de una red privada: pide al superadmin que la añada a la lista permitida»

Escenario: permiso denegado, tipos del sistema
  Dado "ana" (user)
  Cuando abre la pantalla
  Entonces no ve la sección «Avisos del sistema»

Escenario: ocultar nombres en un webhook público (U2)
  Cuando "ana" da de alta un webhook a https://ntfy.sh/tema
  Entonces el canal aparece con «Ocultar nombres» marcado y puede desmarcarlo

Escenario: obligatorio
  Cuando mira security.password_reset
  Entonces el interruptor está fijo con «Este aviso no se puede desactivar»

Escenario: canal desactivado
  Dado un canal Disabled(too_many_failures)
  Cuando pulsa «Reactivar»
  Entonces la PWA ofrece «Probar» y el canal vuelve a Active

Escenario: error, 412
  Cuando guarda un canal cambiado en otra pestaña
  Entonces muestra «Otra persona lo cambió; revisa los datos» y conserva lo elegido
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Formularios, traducción de errores, el secreto fuera del *store* |
| E2E | Pantalla con axe, teclado y el receptor de pruebas |

## Notas de diseño
- Mismo patrón que los secretos de los Tokens (0037) y de los clientes confidenciales (0309).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
