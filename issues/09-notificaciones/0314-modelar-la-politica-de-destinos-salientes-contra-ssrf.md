---
id: 0314
titulo: Modelar la política de destinos salientes contra el SSRF: URL, clases de dirección, puertos y lista permitida
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0018]
depende_de: [0312]
estado: pendiente
---

## Contexto
Decisión del usuario: por defecto solo destinos `https` públicos; privados, locales o *loopback* solo con la lista permitida del superadmin; DNS validado en cada envío y sin redirecciones. Esta pieza es la lógica pura que usan la validación al guardar y el adaptador al conectar (0328). Ver [notifications.md §8.6](../../docs/modules/notifications.md#86-destinos-salientes-ssrf).

## Alcance
- `OutboundDestinationPolicy` (servicio de dominio, implementa `IOutboundDestinationPolicy`):
  - `CheckUrl(url, purpose)`: absoluta, `https`, sin `userinfo` ni fragmento, ≤ 2048, host DNS válido (IDN a *punycode*, sin punto final) o IP literal canónica; rechaza `2130706433`, `0x7f.1`, `017.0.0.1`, `127.1`.
  - `CheckAddress(ip, port, purpose, allowlist)`: clases de la tabla de §8.6 (pública, privada y local, nunca), extracción de la IPv4 de las mapeadas, NAT64 y 6to4; Teredo e IPv4 compatible rechazadas; puertos públicos de `Notifications:Webhook:PublicPorts`; lista permitida solo para `Webhook`, nunca para `WebPush`.
  - `CheckResolution(addresses, port, …)`: rechaza si **alguna** dirección no se admite.
- Motivos estables (`not_https`, `userinfo_not_allowed`, `non_canonical_ip`, `private_address_not_allowlisted`, `forbidden_address`, `port_not_allowed`…) sin las direcciones resueltas.

## Fuera de alcance
- Lectura de la lista permitida desde Settings (0315). Conexión real (0328).

## Criterios de aceptación
```gherkin
Escenario: público en 443
  Cuando se comprueba 93.184.216.34:443 para un webhook
  Entonces se admite; en el puerto 8080 se rechaza con port_not_allowed

Escenario: privada sin lista permitida
  Cuando se comprueba 192.168.1.10:443
  Entonces se rechaza con private_address_not_allowlisted

Escenario: privada en la lista permitida
  Dada la entrada {cidr: 192.168.1.10/32, ports: [8443]}
  Cuando se comprueba 192.168.1.10:8443
  Entonces se admite; en el 443 se rechaza con port_not_allowed

Escenario: permiso denegado, metadatos de nube aunque estén en la lista
  Dada una lista permitida que contuviera 169.254.169.254
  Cuando se comprueba 169.254.169.254:443
  Entonces se rechaza con forbidden_address

Escenario: IPv4 dentro de IPv6
  Cuando se comprueban ::ffff:127.0.0.1, 64:ff9b::7f00:1 y 2002:7f00:1::1
  Entonces se tratan como 127.0.0.1 y se rechazan sin lista permitida

Escenario: respuesta DNS mixta
  Cuando un nombre resuelve a 93.184.216.34 y a 10.0.0.5
  Entonces se rechaza el envío entero

Escenario: error, formas numéricas no canónicas y credenciales
  Cuando se comprueban https://2130706433/, https://0x7f.1/ y https://u:p@ejemplo.org/
  Entonces se rechazan con non_canonical_ip y userinfo_not_allowed

Escenario: Web Push nunca usa la lista permitida
  Dada la entrada 10.0.0.0/8 en la lista permitida
  Cuando se comprueba 10.0.0.5:443 con propósito WebPush
  Entonces se rechaza
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de verdad con todos los rangos de §8.6 (IPv4 e IPv6) y puertos |
| Dominio (propiedades) | Toda IPv6 con IPv4 dentro se clasifica como esa IPv4; ninguna dirección «Nunca» se admite con ninguna lista permitida generada; añadir entradas nunca hace públicas las privadas para Web Push |

## Notas de diseño
- Solo `System.Net.IPAddress` y aritmética de prefijos; sin dependencias.
- `http` no se admite ni para la lista permitida ([Q121](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
