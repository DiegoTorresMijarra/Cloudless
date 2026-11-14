---
id: 0342
titulo: Probar la seguridad de los destinos salientes: SSRF, conexiones no reutilizadas y endpoints push falsos
epica: E9 Notificaciones
tipo: test
tamaño: M
adrs: [ADR-0038, ADR-0017]
depende_de: [0330, 0333]
estado: pendiente
---

## Contexto
Amenazas de los destinos salientes de [notifications.md §8.6 y §14](../../docs/modules/notifications.md#86-destinos-salientes-ssrf), probadas de extremo a extremo contra el servidor en contenedores.

## Alcance
- **Cambio de la revisión del PR #20 (N12)**: este issue se queda con los destinos salientes; la inyección, las fugas, los permisos y la tormenta pasan a [0348](0348-probar-la-inyeccion-las-fugas-los-permisos-y-la-tormenta-de-avisos.md).
- SSRF con un DNS de pruebas: *rebinding*, respuestas mixtas, IPv4 mapeada, SIIT, NAT64, 6to4, `0.0.0.0`, `::1` frente a `::/96`, `169.254.169.254`, `fd00:ec2::254`, `100.100.100.200`, servicios del despliegue (U4), formas numéricas, puertos, redirecciones 301/302/307 hacia privadas, `HTTPS_PROXY`.
- Conexiones no reutilizadas (B1): un cambio de DNS o de la lista permitida entre dos envíos seguidos se aplica al segundo.
- *Endpoints* push falsos y hacia la red privada.

## Fuera de alcance
- Inyección, fugas, permisos y tormenta (0348). E2E de pantallas (0343).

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

Escenario: cambio de DNS entre dos envíos seguidos
  Dado un webhook a un nombre que resuelve a una IP pública y un primer envío entregado
  Cuando el DNS de pruebas pasa a devolver 10.0.0.5 y se hace un segundo envío en menos de un segundo
  Entonces el segundo abre una conexión nueva, se rechaza con destination_not_allowed y no llega nada a 10.0.0.5

Escenario: permiso denegado, la lista permitida no abre la base de datos
  Dado 10.0.0.0/8 en la lista permitida y PostgreSQL del despliegue en 10.0.0.3
  Cuando un webhook apunta a https://10.0.0.3:5432/
  Entonces se rechaza con forbidden_address y no hay conexión a 10.0.0.3

Escenario: metadatos dentro de rangos privados
  Dado 100.64.0.0/10 y fc00::/7 en la lista permitida
  Cuando un nombre resuelve a 100.100.100.200 o a fd00:ec2::254
  Entonces se rechaza con forbidden_address

Escenario: error, endpoint push hacia la red privada
  Dado un host de servicio push permitido que el DNS de pruebas resuelve a 192.168.1.1
  Cuando se registra la suscripción o se entrega
  Entonces se rechaza sin conexión
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con Testcontainers, el receptor y el servicio push de 0327 y un DNS de pruebas |

## Notas de diseño
- El DNS de pruebas y el conector de *sockets* se inyectan en el adaptador (0328, N11); la conexión real se hace contra el receptor de 0327.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
