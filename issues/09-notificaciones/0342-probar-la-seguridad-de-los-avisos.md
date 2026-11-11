---
id: 0342
titulo: Probar la seguridad de los avisos: SSRF, endpoints push falsos, inyección, fugas, permisos y tormenta de eventos
epica: E9 Notificaciones
tipo: test
tamaño: M
adrs: [ADR-0038, ADR-0039, ADR-0017]
depende_de: [0324, 0330, 0333, 0334, 0335]
estado: pendiente
---

## Contexto
Amenazas de [notifications.md §14](../../docs/modules/notifications.md#14-privacidad-y-seguridad), probadas de extremo a extremo contra el servidor en contenedores.

## Alcance
- SSRF con un DNS de pruebas: *rebinding*, respuestas mixtas, IPv4 mapeada, NAT64, 6to4, `0.0.0.0`, `169.254.169.254`, formas numéricas, puertos, redirecciones 301/302/307 hacia privadas, `HTTPS_PROXY`.
- *Endpoints* push falsos y hacia la red privada.
- Inyección en plantillas con nombres de Dispositivo y Espacio hostiles en todos los formatos.
- Fugas: ningún aviso contiene nombres de ficheros, rutas, `clientPath`, nombres de Jobs ni datos de otro usuario; los `system.*` sin nombres; secretos ausentes de logs, auditoría y API.
- Permisos de todos los endpoints (tabla de credenciales) y del *feed*.
- Tormenta: 10 000 `BackupRunFailed` del mismo Job y 1000 de Jobs distintos.

## Fuera de alcance
- E2E de pantallas (0343).

## Criterios de aceptación
```gherkin
Escenario: redirección a una dirección privada
  Dado un receptor público que responde 307 hacia http://10.0.0.1/
  Cuando se entrega
  Entonces no hay conexión a 10.0.0.1 y la entrega queda Failed(redirect_not_allowed)

Escenario: rebinding
  Dado un nombre que alterna entre pública y 127.0.0.1
  Cuando se entregan 20 avisos
  Entonces ninguna conexión llega a 127.0.0.1

Escenario: permiso denegado en toda la API
  Cuando cada credencial (otro usuario, admin, superadmin, API key, OAuthClient, Device) llama a cada endpoint de §11
  Entonces la respuesta coincide con la tabla de permisos y los denegados se auditan

Escenario: sin fugas
  Dado un backup con ficheros "secreto.pdf" en "/home/ana/privado"
  Cuando se generan todos los avisos de backup
  Entonces ningún mensaje, carga Web Push, cuerpo de webhook ni entrega del feed contiene "secreto" ni "privado"

Escenario: tormenta
  Cuando llegan 10 000 BackupRunFailed del mismo Job en un minuto
  Entonces hay un aviso con Count 10 000 y como mucho una entrega por canal

Escenario: error, inyección
  Dado un Dispositivo con controles bidi, saltos de línea y markdown
  Cuando se entrega por ntfy, JSON y Web Push
  Entonces el texto llega saneado y como dato en los tres
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con Testcontainers, el receptor y el servicio push de 0327 y un DNS de pruebas |

## Notas de diseño
- El DNS de pruebas se inyecta con el resolvedor del adaptador (0328).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
