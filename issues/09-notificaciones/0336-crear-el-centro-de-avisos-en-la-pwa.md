---
id: 0336
titulo: Crear el centro de avisos en la PWA con contador de no leídas
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0038]
depende_de: [0153, 0335]
estado: pendiente
---

## Contexto
Decisión del usuario: centro de avisos en la PWA con contador de no leídas, marcar como leído e historial. Ver [pwa.md §17.1 y §17.2](../../docs/modules/pwa.md#172-contador-y-navegación).

## Alcance
- Ruta `/notifications`: lista virtual por fecha, no leídos destacados, gravedad con icono y texto (no solo color), «Marcar todo como leído», carga incremental por cursor.
- Campana en la navegación (0153) con la suma de no leídos y del contador de la bandeja de aprobaciones si existe; refresco al entrar, al volver a la pestaña y cada 60 s con la pestaña visible.
- Abrir un aviso: construye la ruta desde `route` y `params` (lista cerrada) y lo marca leído; una ruta desconocida no navega.
- **Cambio de la revisión del PR #20 (N6)**: ruta `/notifications/:noticeId` sin pantalla propia, destino de Web Push. Pide el aviso (`GET …/inbox/{id}`), lo marca leído y redirige a su enlace; si no existe o es de otro usuario, muestra el texto común de «no existe» y lleva a `/notifications`.
- Textos como interpolación de Angular (sin `[innerHTML]`).

## Fuera de alcance
- Preferencias y canales (0338). Web Push (0337).

## Criterios de aceptación
```gherkin
Escenario: contador y lectura
  Dado "ana" con 2 avisos sin leer
  Cuando abre la PWA
  Entonces la campana muestra 2; al abrir uno navega a su ruta y la campana muestra 1

Escenario: inyección
  Dado un aviso cuyo resumen contiene "<img src=x onerror=alert(1)>"
  Cuando se muestra
  Entonces se ve como texto y no se ejecuta nada

Escenario: enlace de Web Push (N6)
  Dado un aviso approval.pending sin leer de "ana"
  Cuando "ana" abre /notifications/{noticeId}
  Entonces el aviso queda leído y la PWA navega a /approvals/{approvalId}

Escenario: ruta desconocida
  Dado un aviso con route "otra"
  Cuando se abre
  Entonces no navega y muestra «No se puede abrir este aviso»

Escenario: permiso denegado
  Dado un aviso de otro usuario (id manipulado en la URL)
  Cuando la API responde 404
  Entonces la PWA muestra el texto común de «no existe»

Escenario: error de red
  Cuando falla la carga del centro de avisos
  Entonces muestra «No se pudo cargar» con «Reintentar» y la campana conserva el último valor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Construcción de rutas, *store* del contador |
| E2E | Pantalla con axe en tema claro y oscuro, teclado |

## Notas de diseño
- Sin *polling* con la pestaña oculta.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
