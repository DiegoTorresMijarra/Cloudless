---
id: 0439
titulo: Gestionar vínculos, pauta, «Replicar ahora» y Ejecuciones de réplica en la PWA
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0044, ADR-0042]
depende_de: [0390, 0421, 0438]
estado: pendiente
---

## Contexto
Decisiones del usuario: vínculos por Espacio o carpeta desde la PWA; pauta por vínculo (diaria por defecto) y «ejecutar ahora». Ver [pwa.md §19.1](../../docs/modules/pwa.md#191-rutas-nuevas).

## Alcance
- `/replicas/:targetId/bindings/new` y `/:bindingId`: raíz con el selector de Espacios y carpetas de E5, modo, pauta (intervalo o cron con zona, «Diaria» por defecto), volcado solo con servidor completo y contraseña `export_dump`; pausar, reanudar y quitar (con el aviso de que lo suyo pasará a la papelera remota).
- «Replicar ahora» por vínculo y por Destino; «Reconciliar»; «Verificar todo» con la estimación previa.
- `/replicas/runs/:runId`: el informe de E10 con peticiones por tipo, bytes subidos y vínculo.
- Avisos de Object Lock (§19.4) en la edición del Destino.

## Fuera de alcance
- Restaurar (0440); conectar, reconectar y baja (0441).

## Criterios de aceptación
```gherkin
Escenario: vínculo diario
  Cuando el superadmin vincula /Familia/Fotos sin tocar la pauta
  Entonces el vínculo aparece con «Diaria» y modo «Solo la versión actual»

Escenario: volcado
  Cuando crea un vínculo de servidor completo con volcado
  Entonces la PWA pide la contraseña con purpose export_dump

Escenario: replicar ahora
  Cuando pulsa «Replicar ahora» en un vínculo
  Entonces ve la Ejecución en curso y, al terminar, su informe

Escenario: verificación completa
  Cuando pulsa «Verificar todo»
  Entonces ve antes el volumen a descargar y tiene que confirmarlo

Escenario: permiso denegado
  Dado un usuario user
  Cuando abre /replicas/runs/:runId de una Ejecución de réplica
  Entonces ve «No tienes acceso»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Formulario de vínculo, pauta, contraseña |
| E2E | Lo cubre 0446 |

## Notas de diseño
- El selector de raíces no ofrece ficheros (solo Espacios y carpetas).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
