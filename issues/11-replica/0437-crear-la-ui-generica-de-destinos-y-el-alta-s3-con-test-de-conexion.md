---
id: 0437
titulo: Crear la UI genérica de Destinos por tipo de adaptador y el alta S3 con test de conexión
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0027, ADR-0044, ADR-0043]
depende_de: [0389, 0413]
estado: pendiente
---

## Contexto
Decisión del usuario: UI genérica de Destinos por tipo de adaptador (ADR-0015): alta, edición, test de conexión y estado. Ver [pwa.md §19](../../docs/modules/pwa.md#19-ampliaciones-de-e11).

## Alcance
- Rutas `/replicas`, `/replicas/new` y `/replicas/:targetId` (detalle y edición), solo superadmin, en Administración; no en el APK.
- Formulario dibujado con el descriptor (`GET /api/replication/target-kinds`): tipos de campo, grupos, validación, ayudas por clave de traducción; campos `secret` de solo escritura («Configurado» / «Cambiar»).
- Paso de perfil con la etiqueta «sin probar» en los de proveedores y el aviso de coste de Wasabi.
- Test de conexión con los pasos y su estado (incluidas las reglas de ciclo de vida y las escrituras condicionales).
- **Object Lock** (U1, U2): solo seleccionable si el test lo vio activo **y** `features.objectLockAvailable`; si no, «No disponible en esta versión». Modo `Governance` por defecto y `Compliance` en «Opciones avanzadas» con el tope de 90 días; al activarlo, cambiar de modo o alargar la papelera con él activo, la PWA pide la contraseña y muestra la fecha de fin de la retención y el aviso de coste (pwa.md §19.4).
- Contraseña `replica_key` con el diálogo de 0306 al dar de alta y al cambiar conexión o credenciales (`draftId` generado al empezar); **una sola vez** en el alta: el kit llega en la misma respuesta.
- Lista con estado, modo de acceso, host, kit confirmado, Object Lock, vínculos y retenciones; desactivar y habilitar.
- `LocalDisk` en la lista de tipos enlaza al asistente de E10.
- Errores de pwa.md §19.5; axe sin infracciones `serious` ni `critical` en tema claro y oscuro.

## Fuera de alcance
- Kit (0438), vínculos y Ejecuciones (0439), restaurar (0440), conectar, reconectar y baja (0441).

## Criterios de aceptación
```gherkin
Escenario: alta con test
  Dado el superadmin en la PWA
  Cuando rellena el perfil SeaweedFs, la conexión y las credenciales y pulsa «Probar conexión»
  Entonces ve los nueve pasos en verde y puede continuar (replication-s3.md §9.1)

Escenario: test fallido
  Cuando las credenciales son incorrectas
  Entonces el paso de credenciales sale en rojo con «Credenciales rechazadas» y no puede continuar

Escenario: secreto de solo escritura
  Dado un Destino existente
  Cuando abre la edición
  Entonces la clave secreta aparece como «Configurado» y no está en el DOM ni en el estado

Escenario: permiso denegado
  Dado un admin
  Cuando navega a /replicas
  Entonces ve «No tienes acceso» y la PWA no llama a la API

Escenario: Object Lock no disponible
  Dado features.objectLockAvailable = false
  Cuando el superadmin llega al paso de Object Lock
  Entonces el campo está desactivado con «No disponible en esta versión»

Escenario: Object Lock Compliance
  Dado Object Lock disponible y admitido
  Cuando elige Compliance en opciones avanzadas
  Entonces ve el tope de 90 días, la fecha de fin de la retención y el aviso de coste, y la PWA pide la contraseña

Escenario: endpoint no permitido
  Cuando el endpoint es una IP de casa sin lista permitida
  Entonces ve el mensaje de destination_not_allowed con el enlace a la lista permitida
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Renderizado del descriptor, campos secretos, guardas de ruta |
| E2E | Lo cubre 0446 |

## Notas de diseño
- El descriptor manda claves de traducción, no textos **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
