---
id: 0438
titulo: Probar la seguridad de la réplica: secretos, SSRF del endpoint, objetos manipulados, relevo y permisos
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0043, ADR-0044, ADR-0045, ADR-0038, ADR-0025]
depende_de: [0406, 0424, 0426, 0432]
estado: pendiente
---

## Contexto
Tabla de amenazas de [replication.md §18.24](../../docs/modules/replication.md#1824-seguridad) y riesgos de [§18.23](../../docs/modules/replication.md#1823-riesgos-y-casos-límite).

## Alcance
- **Secretos**: una pasada completa (alta, kit, vínculos, Ejecuciones, reconciliación, restauración, reconstrucción, baja) con captura de logs, auditoría, avisos, respuestas de la API y el volcado; ninguno contiene la clave (Base32, hex, Base64) ni la clave secreta del proveedor.
- **SSRF**: endpoints a *loopback*, enlace local y metadatos, IPv6 con IPv4 dentro, nombres que cambian de IP entre validar y conectar, redirecciones `3xx`, el motor de Blobs propio y la base de datos, todo rechazado sin peticiones.
- **Objetos manipulados**: Blob cambiado, cambiado de nombre o truncado; segmento del manifiesto alterado; marcador con JSON hostil o enorme; confirmación con nombres con `../` o caracteres de control → falla el descifrado o la validación, nunca se escribe fuera del destino.
- **Relevo**: dos servidores sobre la misma réplica; el anterior no confirma nada tras el relevo.
- **Permisos**: tabla de todas las rutas de §18.18 con superadmin Pwa, admin, user, Token, OAuthClient y Device.

## Fuera de alcance
- Proveedores reales.

## Criterios de aceptación
```gherkin
Escenario: sin secretos
  Dado la pasada completa
  Cuando se buscan la clave y la clave secreta del proveedor en todo lo capturado
  Entonces no aparecen

Escenario: rebinding
  Dado un nombre que resuelve a una IP pública al validar y a 127.0.0.1 al conectar
  Cuando se abre una sesión
  Entonces la conexión se hace solo a la IP validada o no se hace

Escenario: nombre hostil en el manifiesto
  Dado un manifiesto con un Nodo llamado "../../etc"
  Cuando se restaura su carpeta
  Entonces ValidateName lo rechaza y no se crea nada fuera del destino

Escenario: permiso denegado en todas las rutas
  Cuando cada tipo de principal llama a cada ruta de la réplica
  Entonces solo el superadmin en Sesión Pwa pasa, y el resto recibe el 403 de su tabla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con PostgreSQL, el motor S3 local y el conector falso de 0328 |

## Notas de diseño
- Los nombres del manifiesto son datos no confiables aunque estén autenticados (los pudo escribir un servidor comprometido).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
