---
id: 0423
titulo: Verificar la réplica por muestreo barato o de forma completa y publicar el informe
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0040]
depende_de: [0421]
estado: pendiente
---

## Contexto
E10 verifica por muestreo; en S3 releer cuesta peticiones y salida, así que el muestreo por defecto es barato. Ver [replication-s3.md §14](../../docs/modules/replication-s3.md#14-fallos-reintentos-reanudación-y-costes), «Verificación».

## Alcance
- Muestreo por Ejecución: `HEAD` de `VerifySampleObjects` (100) objetos subidos en ella (tamaño = `StoredSize`); descarga y descifrado de `VerifyDeepSampleObjects` (5) objetos al azar de todo el Destino, de como mucho `DeepVerifyMaxObjectBytes`; `HEAD` del volcado subido.
- **Porción rotatoria** (revisión del PR #23): cada Ejecución hace además `HEAD` de `⌈objetos vivos / VerifyRotationDays⌉` objetos antiguos siguiendo `VerifyCursor` por nombre, para que todos se comprueben al menos una vez cada `VerifyRotationDays` (30) con la pauta diaria. Un `HEAD` con **404** marca el objeto `Missing` y pone `ReconcileRequired` (la reconciliación se hace antes de la siguiente Ejecución).
- Verificación completa (`RequestVerifyRun`, Ejecución `Verify`): descarga, descifra y comprueba todo; la API devuelve antes una estimación de bytes y peticiones.
- Fallo → `verify_mismatch`, `Corrupt = true`, `CompletedWithErrors`; la siguiente Ejecución lo vuelve a subir (con Object Lock, como versión nueva).
- Informe con peticiones por tipo, bytes y verificación; rutas solo para el superadmin.

## Fuera de alcance
- Reconciliación (0424).

## Criterios de aceptación
```gherkin
Escenario: rotación completa
  Dado un Destino con 30 000 objetos vivos y una Ejecución diaria
  Cuando pasan 30 Ejecuciones
  Entonces cada objeto ha recibido al menos un HEAD

Escenario: objeto desaparecido
  Dado un objeto que una regla del proveedor ha expirado
  Cuando la porción rotatoria le hace HEAD y recibe 404
  Entonces queda Missing y el Destino ReconcileRequired

Escenario: muestreo
  Dado una Ejecución que sube 500 objetos
  Cuando se verifica
  Entonces se hacen 100 HEAD y 5 descargas, y el informe lo cuenta

Escenario: objeto truncado en el proveedor
  Dado un objeto que alguien ha sobrescrito en el proveedor con menos bytes
  Cuando el muestreo lo incluye
  Entonces verify_mismatch, Corrupt y la siguiente Ejecución lo vuelve a subir

Escenario: verificación completa
  Cuando el superadmin la pide
  Entonces recibe antes la estimación y la Ejecución Verify descifra todos los objetos

Escenario: permiso denegado
  Dado un usuario sin rol de superadmin
  Cuando pide la verificación completa
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Con el motor local, alterando objetos por fuera del adaptador |

## Notas de diseño
- Cifras: **propuesta local**, ajustes de negocio por Destino.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
