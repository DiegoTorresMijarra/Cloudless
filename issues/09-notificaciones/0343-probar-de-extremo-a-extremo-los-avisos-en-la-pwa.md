---
id: 0343
titulo: Probar de extremo a extremo el centro de avisos, las preferencias, los webhooks y Web Push en la PWA
epica: E9 Notificaciones
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0027, ADR-0038]
depende_de: [0014, 0337, 0338, 0339]
estado: pendiente
---

## Contexto
E2E con Playwright de las pantallas de E9 contra el servidor en contenedores. Ver [pwa.md §17](../../docs/modules/pwa.md#17-ampliaciones-de-e9).

## Alcance
- Flujos: un evento real (fallo de backup provocado con el protocolo desde los datos de prueba, o una aprobación) llega al centro de avisos y al receptor de webhooks de pruebas; alta de webhook con el secreto; preferencias; activación de Web Push con `SwPush` simulado; pantallas del superadmin.
- axe en tema claro y oscuro; escritorio y móvil.

## Fuera de alcance
- Android (0345).

## Criterios de aceptación
```gherkin
Escenario: de evento a aviso
  Dado "ana" con un webhook JSON hacia el receptor de pruebas (en la lista permitida)
  Cuando falla un backup de su Dispositivo
  Entonces la campana muestra 1, el aviso abre el informe y el receptor recibe un cuerpo firmado verificable

Escenario: permiso denegado
  Dado "ana" (user)
  Cuando navega a /admin/notifications
  Entonces vuelve al inicio con el aviso de permiso

Escenario: accesibilidad
  Cuando se recorren /notifications y /account/notifications
  Entonces axe no da infracciones serious ni critical en los dos temas

Escenario: error, receptor caído
  Dado el receptor parado
  Cuando fallan 5 entregas seguidas (reloj acelerado en el servidor de pruebas)
  Entonces el canal aparece desactivado con su motivo y el aviso notifications.channel_disabled en la campana
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Los escenarios con Playwright y axe |

## Notas de diseño
- El receptor de pruebas entra en la lista permitida con la siembra del entorno de pruebas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
