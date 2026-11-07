---
id: 0172
titulo: Mostrar el aviso de restablecimiento por un admin y la actividad de seguridad en «Mi cuenta» (Q62)
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0027]
depende_de: [0151, 0152]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q62](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): tras el primer inicio de sesión después de un restablecimiento hecho por un admin, aviso con quién y cuándo hasta que el usuario lo marca como leído; también en «Mi cuenta», en la actividad reciente de seguridad. La API la da 0151. Ver [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta) e [identity.md §12.1](../../docs/modules/identity.md#121-aviso-de-restablecimiento-por-un-admin-q62).

## Alcance
- Tras cada inicio de sesión, `GET /api/me/security-notices`; si hay avisos, diálogo que no se cierra con `Escape` ni pulsando fuera: «Tu contraseña la restableció {nombre} ({usuario}) el {fecha}. Si no lo pediste, cámbiala y avisa al superadmin», con «Entendido» (`POST …/acknowledge`) y enlace a cambiar la contraseña. Con `issuedBy` null: «…se restableció desde el servidor».
- Sección «Actividad de seguridad» en `/account` (pantalla de 0035) con `GET /api/me/security-activity`: último cambio de contraseña y restablecimientos con quién, cuándo y si se marcó como leído.

## Fuera de alcance
- Notificación por Web Push (E9).

## Criterios de aceptación
```gherkin
Escenario: aviso tras el restablecimiento
  Dado "marta" (admin) que restablece la contraseña de "pablo" y "pablo" acepta el enlace
  Cuando "pablo" inicia sesión
  Entonces ve el diálogo con "marta" y la fecha, no lo puede cerrar con Escape y, al pulsar "Entendido", no vuelve a aparecer en el siguiente inicio de sesión

Escenario: actividad de seguridad
  Dado el aviso ya leído
  Cuando "pablo" abre /account
  Entonces ve el restablecimiento de "marta" con su fecha y la fecha de lectura

Escenario: error al marcar como leído
  Dado la API de acknowledge respondiendo 503
  Cuando "pablo" pulsa "Entendido"
  Entonces el diálogo sigue abierto con "No se pudo guardar; inténtalo otra vez"

Escenario: permiso denegado, avisos de otro usuario
  Dado el aviso de "pablo"
  Cuando "lucia" llama a POST /api/me/security-notices/{id}/acknowledge con ese id
  Entonces responde 404 notice_not_found y el aviso de "pablo" sigue sin leer

Escenario: accesibilidad del diálogo
  Dado el diálogo del aviso
  Cuando se usa con el teclado
  Entonces el foco empieza en el texto, "Entendido" es alcanzable y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Diálogo no descartable; textos con y sin `issuedBy` |
| E2E (Playwright) | Los escenarios con el flujo de restablecimiento de E1 |

## Notas de diseño
- El nombre del admin se muestra por interpolación (escapada).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
