---
id: 0249
titulo: Mostrar el estado de las copias del móvil y ofrecer de forma opcional la exención de batería
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0236, 0241, 0242, 0246]
estado: pendiente
---

## Contexto
Decisión del usuario: la app ofrece de forma opcional pedir la exención de la optimización de batería explicando su efecto; si no se concede, el backup funciona con los límites de Doze y el estado lo muestra. Ver [app-android.md §7.4](../../docs/modules/app-android.md#74-doze-cuotas-y-exención-de-batería) y [pwa.md §15.2](../../docs/modules/pwa.md#152-pantallas-nuevas-solo-en-el-apk).

## Alcance
- Pantalla `/this-device`: vinculación y credencial (sin secretos), Jobs con próxima y última Ejecución, orígenes con sonda y permiso, avisos del motor (`StatusNote`: reloj, `426`, `507` con lo que falta, origen vacío de forma sospechosa…), «Copiar ahora» y «Detener».
- Batería: estado de la optimización y de Doze; tarjeta «Mejorar la puntualidad de las copias» con la explicación y el botón que llama a `requestBatteryExemption` (nunca automático); sin exención y sin Ejecución correcta en 3 × el intervalo, aviso de retraso.
- Permiso de notificaciones: estado y botones `requestNotificationPermission` y `openNotificationSettings`.

## Fuera de alcance
- Actualizaciones (0251). Notificaciones (0250).

## Criterios de aceptación
```gherkin
Escenario: estado con la optimización activa
  Dado el móvil sin exención
  Cuando el usuario abre «Este móvil»
  Entonces ve «Optimización de batería activa: las copias pueden retrasarse» y la fecha de la última Ejecución correcta

Escenario: pedir la exención
  Dado la tarjeta de batería
  Cuando el usuario pulsa el botón y acepta en el diálogo del sistema
  Entonces el estado pasa a «Sin restricciones de batería»

Escenario: permiso denegado a la exención
  Dado el diálogo del sistema
  Cuando el usuario la rechaza
  Entonces el estado sigue mostrando la optimización activa y no se vuelve a pedir sola

Escenario: error, cuota insuficiente
  Dado la última Ejecución fallida con quota_exceeded y 2 GiB que faltan
  Cuando se abre «Este móvil»
  Entonces el Job muestra «No cabe: faltan 2 GiB» con un enlace a la PWA

Escenario: retraso por Doze
  Dado un Job de intervalo 60 min sin Ejecución correcta en 4 h y sin exención
  Cuando se abre «Este móvil»
  Entonces aparece el aviso de retraso con la sugerencia de la exención

Escenario: Copiar ahora
  Dado el Job "Fotos" sin Ejecución en curso
  Cuando el usuario pulsa «Copiar ahora»
  Entonces se lanza una Ejecución manual y el progreso aparece en la pantalla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Pantalla con estados simulados, textos, axe en tema claro y oscuro |
| Integración (emulador) | Diálogo de la exención con UI Automator y `dumpsys deviceidle whitelist` |

## Notas de diseño
- El texto de la exención explica que consume algo más de batería.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
