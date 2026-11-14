---
id: 0330
titulo: Enviar webhooks ntfy y JSON genérico firmado con HMAC y marca de tiempo
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0020, ADR-0017]
depende_de: [0328, 0329]
estado: pendiente
---

## Contexto
Decisión del usuario: ntfy con plantilla predefinida y JSON genérico firmado con HMAC; sin Telegram. Ver [notifications.md §8.5](../../docs/modules/notifications.md#85-webhooks).

## Alcance
- `INotificationChannel` `Webhook` en `DeviceCloud.Adapters.Notifications.Http`:
  - ntfy: `POST` a la URL configurada **sin su último segmento** (N9; admite servidores con ruta base) con `{topic, title, message, priority, tags, click, markdown: false}` y `Bearer` opcional; sin `actions`.
  - Firma con el formato exacto de [notifications.md §8.5](../../docs/modules/notifications.md#85-webhooks) (N8): clave = bytes UTF-8 de `dc_whs_…`, mensaje = `t.deliveryId.cuerpo`, hexadecimal en minúsculas, con el vector de prueba publicado.
  - Cada envío con conexión nueva (B1, 0328).
  - JSON: cuerpo `version 1`, cabeceras `DeviceCloud-Delivery`, `DeviceCloud-Event`, `DeviceCloud-Signature: t=…,v1=…` (dos `v1` durante el solape).
- `HideNames` aplicado al enviar. Enlace absoluto con la `PublicUrl` canónica.
- Hereda la suite de 0327.

## Fuera de alcance
- Gotify ([Q125](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Criterios de aceptación
```gherkin
Escenario: JSON firmado
  Dado un webhook json con el secreto S
  Cuando se entrega un aviso
  Entonces el receptor recibe DeviceCloud-Signature con t y v1 = HMAC-SHA256(S, "t.deliveryId.cuerpo") verificable

Escenario: reintento
  Cuando el primer intento recibe 503 y el segundo 200
  Entonces los dos llevan el mismo DeviceCloud-Delivery y distinta t

Escenario: solape de rotación
  Dado un secreto rotado hace 1 h
  Cuando se entrega
  Entonces la cabecera lleva dos v1, una por secreto; pasadas 24 h, solo una

Escenario: ntfy
  Cuando se entrega a https://ntfy.ejemplo.org/mi-tema
  Entonces el receptor recibe POST / con topic "mi-tema", click al enlace profundo, markdown false, sin actions y, con hideNames (destino público, U2), sin el nombre del Dispositivo

Escenario: vector de prueba de la firma (N8)
  Dado el secreto dc_whs_AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8, t 1763107200, deliveryId 0193a7b2-5c1e-7d3f-8a90-1b2c3d4e5f60 y el cuerpo {"version":1,"type":"notifications.test"}
  Cuando se firma
  Entonces v1 es 0a106c22f8d526d1c8ba635bc5da45cc99ea7cfb523b0cf597e98485a3b56a0f

Escenario: ntfy con ruta base (N9)
  Dado un canal ntfy con la URL https://casa.ejemplo.org/ntfy/mi-tema
  Cuando se entrega
  Entonces el receptor recibe POST /ntfy/ con topic "mi-tema"

Escenario: dos envíos seguidos con un cambio de DNS entre ellos (B1)
  Dado un webhook JSON entregado a un nombre público
  Cuando el DNS de pruebas pasa a una dirección privada no permitida y se entrega el siguiente aviso de inmediato
  Entonces el segundo envío abre conexión nueva y queda Failed(destination_not_allowed) sin llegar a la dirección privada

Escenario: inyección
  Dado un Dispositivo llamado "**negrita** [x](javascript:alert(1))"
  Cuando se entrega a ntfy y a JSON
  Entonces el texto llega como dato, saneado, con markdown false, y el JSON está bien formado

Escenario: permiso denegado, la lista permitida cambia
  Dado un webhook a 10.0.0.5 permitido
  Cuando el superadmin quita la entrada y se entrega
  Entonces el resultado es Failed(destination_not_allowed)

Escenario: error, el receptor responde 400
  Cuando el receptor responde 400
  Entonces la entrega queda Failed y cuenta para la desactivación
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de 0327 contra el adaptador y el receptor de pruebas |
| Unidad | Firma con vectores fijos; formato de ntfy |

## Notas de diseño
- La pantalla del canal documenta cómo verificar: rechazar `t` con más de 5 minutos y `deliveryId` repetidos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
