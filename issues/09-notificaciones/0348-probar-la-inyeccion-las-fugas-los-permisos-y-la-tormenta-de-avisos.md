---
id: 0348
titulo: Probar la inyección en las plantillas, las fugas de datos, los permisos de toda la API y la tormenta de avisos
epica: E9 Notificaciones
tipo: test
tamaño: M
adrs: [ADR-0038, ADR-0039, ADR-0025, ADR-0017]
depende_de: [0324, 0330, 0333, 0334, 0335, 0346, 0347]
estado: pendiente
---

## Contexto
Sale de dividir 0342 en la revisión independiente del PR #20 (N12): 0342 se queda con los destinos salientes y este issue con el contenido, los permisos y el volumen. Ver [notifications.md §14](../../docs/modules/notifications.md#14-privacidad-y-seguridad).

## Alcance
- Inyección en plantillas con nombres de Dispositivo y Espacio hostiles en ntfy, JSON, Web Push, el *feed* Android y el centro de avisos.
- Fugas: ningún aviso contiene nombres de ficheros, rutas, `clientPath`, nombres de Jobs, texto de una IA ni datos de otro usuario; los `system.*` sin nombres; «Ocultar nombres» por defecto en un webhook público (U2); secretos ausentes de logs, auditoría y API.
- Permisos de todos los endpoints (tabla de credenciales), con `403 session_kind_not_allowed` para la Sesión `Device` fuera del *feed* (U3).
- Tormenta: 10 000 `BackupRunFailed` del mismo Job y 1000 de Jobs distintos, con el tope y el resumen de 0347 y la reconciliación de 0346 en marcha.

## Fuera de alcance
- Destinos salientes (0342). E2E de pantallas (0343).

## Criterios de aceptación
```gherkin
Escenario: permiso denegado en toda la API
  Cuando cada credencial (otro usuario, admin, superadmin, API key, OAuthClient, Device) llama a cada endpoint de §11
  Entonces la respuesta coincide con la tabla de permisos, la Sesión Device recibe 403 session_kind_not_allowed salvo en el feed, y los denegados se auditan

Escenario: sin fugas
  Dado un backup con ficheros "secreto.pdf" en "/home/ana/privado"
  Cuando se generan todos los avisos de backup
  Entonces ningún mensaje, carga Web Push, cuerpo de webhook ni entrega del feed contiene "secreto" ni "privado"

Escenario: nombres ocultos en un webhook público
  Dado un webhook nuevo a un destino público
  Cuando se entrega un aviso del "Portátil"
  Entonces el cuerpo dice «un Dispositivo» y no «Portátil»

Escenario: tormenta
  Cuando llegan 10 000 BackupRunFailed del mismo Job en un minuto mientras corre ReconcileNotices
  Entonces hay un aviso con Count 10 000 y como mucho una entrega por canal

Escenario: error, inyección
  Dado un Dispositivo con controles bidi, saltos de línea y markdown
  Cuando se entrega por ntfy, JSON, Web Push y el feed
  Entonces el texto llega saneado y como dato en todos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con Testcontainers, el receptor y el servicio push de 0327 |

## Notas de diseño
- La tabla de permisos sale de §6 y §11 de notifications.md y se genera recorriendo las rutas registradas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
