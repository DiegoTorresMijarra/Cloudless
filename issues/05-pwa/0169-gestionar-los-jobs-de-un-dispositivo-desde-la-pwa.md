---
id: 0169
titulo: Gestionar los Jobs de un Dispositivo desde la PWA
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0010, ADR-0011, ADR-0031, ADR-0027]
depende_de: [0037, 0127, 0148, 0155]
estado: pendiente
---

## Contexto
E4 dejó la API de Jobs (0109, 0127): solo el propietario del Dispositivo los gestiona en una sesión interactiva; el superadmin y el admin gestor solo leen (Q74). Decisión del usuario para E5: los orígenes son rutas del Dispositivo escritas a mano con validación de formato (0148); el agente informa en la siguiente Ejecución si no existen; E6 y E7 podrán añadir un selector. Ver [pwa.md §9](../../docs/modules/pwa.md#9-backup-jobs-ejecuciones-y-borrados-masivos) y [backup.md §7.1](../../docs/modules/backup.md#71-pwa-sesión-interactiva).

> **Cambio de Q100** (decisión del usuario, 2026-11-09, PR #15): el servidor rechaza las rutas UNC de Windows (`400 invalid_client_path` con `reason: "network_path_not_supported"`, 0148) y la PWA tiene que explicarlo ([pwa.md §14](../../docs/modules/pwa.md#14-ampliaciones-de-e6)). Se edita este issue en lugar de crear uno de E6 porque el cambio es una fila más de la tabla de validación compartida con 0148, un texto y dos escenarios en el mismo formulario; el issue sigue sin implementar y no pasa de M. Q104 (confirmada) mantiene el selector de carpetas del Dispositivo fuera de E6.

## Alcance
- Pestaña «Copias» en el detalle de cada Dispositivo (pantalla de 0037): lista de Jobs con su última Ejecución, estado y marca de atrasado.
- Formulario de alta y edición (propietario): nombre, destino con el selector de carpeta de 0155, orígenes (nombre y ruta escrita a mano con la validación de formato de la plataforma, la misma tabla que 0148, y ayuda con ejemplos), pauta por intervalo (mínimo 15 min) o cron simple con zona horaria (por defecto la del navegador), «solo Wi-Fi», «solo cargando», filtros, `DeleteMode` con la explicación de `propagate` y del borrado masivo, activado. Edición con `If-Match` (`revision`).
- Aviso de `deviceRootReused` con `deviceRootPath` al guardar.
- Activar, desactivar, «ejecutar ahora» y borrar con confirmación.
- Lectura para el superadmin y el admin gestor (`?userId=`), sin `clientPath` ni botones de gestión.
- **Cambio de Q100**: en un Dispositivo Windows, una ruta UNC (`\\servidor\recurso\…` o `//servidor/recurso/…`) se marca como no válida con «Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo»; el mismo texto si el servidor responde `invalid_client_path` con `reason: "network_path_not_supported"` (con otro `reason` o sin él, el mensaje de formato de siempre). La ayuda del campo avisa de que una letra de unidad de red (`Z:\…`) no se detecta al guardar y que el informe de la Ejecución la mostrará como origen no compatible (`client_source_unsupported`).
- Mensajes de `invalid_client_path`, `invalid_schedule`, `invalid_filter`, `job_name_taken`, `source_name_taken`, `job_limit_reached`, `device_not_active`, `device_root_in_trash`, `node_action_denied` y `412 revision_mismatch`.

## Fuera de alcance
- Ejecuciones e informes (0170) y borrados masivos (0171). Selector de carpetas del Dispositivo (fuera de E6 por Q104; E7).

## Criterios de aceptación
```gherkin
Escenario: crear un Job en el PC
  Dado "lucia" con el Dispositivo Windows "Portátil" y write y backup.manage en "Lucía/Copias"
  Cuando crea "Documentos" con el origen "Docs" = "C:\Users\lucia\Documentos", destino "Copias", cada 60 min y DeleteMode keep
  Entonces el Job aparece activo y, si el DeviceRoot ya existía en otro sitio, ve el aviso con su ruta

Escenario: error, ruta con formato de otra plataforma
  Dado el Dispositivo Linux "Servidor" de "lucia"
  Cuando escribe el origen "D:\Fotos"
  Entonces el formulario lo marca como no válido para Linux; si se fuerza, ve el mensaje de invalid_client_path

Escenario: error, ruta UNC en un Dispositivo Windows (cambio de Q100)
  Dado el Dispositivo Windows "Portátil" de "lucia"
  Cuando escribe el origen "NAS" = "\\nas\fotos"
  Entonces el campo se marca como no válido con "Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo", el error se anuncia al lector de pantalla y no se puede guardar

Escenario: error, el servidor rechaza una ruta de red (cambio de Q100)
  Dado el formulario con la validación local saltada en el test
  Cuando el servidor responde 400 invalid_client_path con reason "network_path_not_supported" para el origen "NAS"
  Entonces el campo "NAS" muestra el mismo texto de unidades de red, no el genérico de formato, y se conserva lo escrito

Escenario: error, edición concurrente
  Dado el Job abierto en dos pestañas
  Cuando las dos guardan cambios
  Entonces la segunda ve "Otra persona lo cambió; revisa los datos" y conserva lo que escribió

Escenario: ejecutar ahora
  Dado el Job activo
  Cuando "lucia" pulsa "Ejecutar ahora"
  Entonces ve "El equipo lo recogerá en su próxima consulta" con la hora

Escenario: permiso denegado, el superadmin solo lee
  Dado el superadmin en el detalle del "Portátil" de "lucia"
  Cuando abre "Copias"
  Entonces ve los Jobs sin la ruta del equipo y sin botones de crear, editar, ejecutar ni borrar; la API responde 404 job_not_found si intenta editar

Escenario: permiso denegado, destino sin write
  Dado "lucia" con backup.manage y sin write en "Fotos familia"
  Cuando elige ese destino y guarda
  Entonces ve el mensaje de node_action_denied y el Job no se crea

Escenario: accesibilidad del formulario
  Dado el formulario de Job
  Cuando se completa solo con el teclado
  Entonces todos los campos tienen etiqueta, los errores se anuncian y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Validación de rutas por plataforma (tabla compartida con 0148, con las rutas UNC y su `reason`), texto según `reason`, formulario de pauta y filtros |
| E2E (Playwright) | Los escenarios con Dispositivos vinculados por un cliente HTTP de pruebas |

## Notas de diseño
- La PWA no calcula los próximos disparos del cron; el servidor valida la expresión (`invalid_schedule`) (decisión local).
- Q100: la PWA no intenta averiguar si una letra de unidad es de red (no puede); solo rechaza lo que también rechaza el servidor.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
