---
id: 0392
titulo: Probar la seguridad del export (marcadores, rutas, Sesión Device, lectura y secretos)
epica: E10 Export a disco externo
tipo: test
tamaño: M
adrs: [ADR-0041, ADR-0042, ADR-0019]
depende_de: [0368, 0377, 0383]
estado: pendiente
---

## Contexto
Tabla de riesgos de [replication.md §14 y §15](../../docs/modules/replication.md#15-seguridad).

## Alcance
- Marcador copiado a otro disco y marcador falsificado (`IdentityMismatch`, sin export, auditado); dos discos con el mismo marcador (`Duplicate`).
- `/media` con enlaces simbólicos que escapan, carpeta vacía de un disco desmontado, `mountinfo` con prefijos parecidos.
- Nombres hostiles (`..`, separadores, controles, bidireccionales, reservados) y manifiesto manipulado con rutas que escapan.
- Sesión `Device`: Destino, Ejecución o Versión de otro Dispositivo o fuera del inventario; rutas de `/api/exports/*`.
- Pérdida de `read` a mitad de una Ejecución del PC; Dispositivo revocado a mitad.
- Secretos: búsqueda en todo el disco (export completo con volcado) de las claves, refresh tokens, Tokens, secretos de webhooks, claves VAPID y la cadena de conexión.

## Fuera de alcance
- Windows (0393).

## Criterios de aceptación
```gherkin
Escenario: marcador copiado
  Dado un segundo disco con la copia del marcador de un Destino "al conectar"
  Cuando se conecta al servidor
  Entonces no se escribe nada en él y se audita replication.target.marker_mismatch

Escenario: permiso denegado, Versión de otro usuario
  Cuando el agente de "ana" pide el contenido de una Versión de "luis" que no está en su inventario
  Entonces 404 content_not_in_inventory

Escenario: secretos
  Dado un export completo con volcado
  Cuando se buscan los secretos conocidos del servidor en todo el disco
  Entonces no aparece ninguno

Escenario: error, manifiesto con rutas que escapan
  Dado un manifiesto con diskPath "../../../root/.ssh/id_rsa"
  Cuando corre un export o una restauración
  Entonces esa ruta se rechaza y no se lee ni se borra nada fuera de DeviceCloud-Export
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los escenarios con PostgreSQL, `tmpfs` y Sesiones `Device` reales |

## Notas de diseño
- Los montajes con privilegios se omiten con `Skip` explícito si el entorno no los permite.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
