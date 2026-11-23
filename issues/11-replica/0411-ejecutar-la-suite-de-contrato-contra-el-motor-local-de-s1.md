---
id: 0411
titulo: Ejecutar ReplicationTargetContract contra el motor S3 local que elija el spike S1
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0005, ADR-0040, ADR-0044]
depende_de: [0002, 0408, 0410]
estado: pendiente
---

## Contexto
Decisión del usuario: los tests de contrato del adaptador corren contra el motor S3 local que elija el spike S1 (SeaweedFS o RustFS), con Testcontainers, nunca contra un proveedor real. **No se cierra hasta que 0002 decida el motor** (a revisar con S1). Ver [replication.md §18.25](../../docs/modules/replication.md#1825-estrategia-de-tests-adr-0017).

## Alcance
- Clase `S3ReplicationTargetContractTests` que hereda `ReplicationTargetContract` (0401) con el motor elegido en un contenedor de Testcontainers (imagen fijada por 0002), un contenedor y prefijo por test.
- El otro motor como perfil **informativo** (no bloquea la CI).
- Casos propios del S3: idempotencia por nombre HMAC, multiparte cortada y reanudada, subidas huérfanas abortadas, purga por lotes, listado paginado, Object Lock (si el motor lo admite; si no, `Skip` con el motivo y la versión de la imagen).
- Transporte de prueba sin TLS hacia la red de Docker; la política de destinos salientes se prueba aparte (0402, 0438).
- Tabla de capacidades medidas del motor (Object Lock, `DeleteObjects`, `ListParts`) anotada en la guía de 0410.

## Fuera de alcance
- Proveedores reales (decisión del usuario).

## Criterios de aceptación
```gherkin
Escenario: suite en verde
  Dado el motor elegido por 0002 en Testcontainers
  Cuando se ejecuta la suite de contrato con el adaptador S3
  Entonces pasan todos los casos de sus capacidades

Escenario: capacidad no admitida
  Dado un motor sin Object Lock
  Cuando se ejecuta la suite
  Entonces los casos de Object Lock salen como omitidos con el motivo, nunca en verde

Escenario: S1 sin decidir
  Dado que 0002 no ha decidido el motor
  Cuando se revisa el issue
  Entonces queda abierto aunque la suite pase con uno de los perfiles
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite completa contra el motor local |

## Notas de diseño
- En la CI va en el trabajo de integración (DinD o socket), como la suite de `IBlobStore`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
