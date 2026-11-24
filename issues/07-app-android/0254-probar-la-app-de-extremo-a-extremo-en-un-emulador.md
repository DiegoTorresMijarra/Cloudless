---
id: 0254
titulo: Probar la app de extremo a extremo en un emulador Android en la CI contra el servidor en contenedor
epica: E7 App Android
tipo: test
tamaño: M
adrs: [ADR-0010, ADR-0017, ADR-0033]
depende_de: [0012, 0242, 0247, 0248, 0250, 0251, 0252]
estado: pendiente
---

## Contexto
Decisión del usuario: integración en un emulador Android en la CI contra el servidor en contenedor. Ver [app-android.md §16](../../docs/modules/app-android.md#16-estrategia-de-tests-adr-0017).

## Alcance
- *Job* `android-e2e` en `ubuntu-latest` con KVM: emulador del SDK (sin acciones de terceros, Q105) con API 36 en cada PR y API 29 en una ejecución diaria (**propuesta local**); imagen del servidor (0012) con PostgreSQL por Testcontainers o compose, alcanzable en `10.0.2.2` con TLS de la CA de pruebas (`debug-overrides`).
- Pruebas instrumentadas de la app de depuración con UI Automator: configurar servidor, iniciar sesión, vincular, crear un Job con «Elegir carpeta» y otro con «Cámara y galería», primera copia, incremental, borrado con `propagate`, borrado masivo pendiente y su notificación, permiso SAF revocado y tarjeta virtual expulsada sin borrados, `relink_required` y revinculación, `426` con un servidor que exige otra versión, actualización a un APK de prueba.
- Comprobación final en el servidor: Nodos, Versiones y papelera esperados en el `DeviceRoot`.

## Fuera de alcance
- Medidas de batería, Doze real y fabricantes (0257).

## Criterios de aceptación
```gherkin
Escenario: primera copia e incremental
  Dado el emulador con 50 fotos y una carpeta SAF con 20 ficheros
  Cuando se vincula, se crean los dos Jobs y se ejecutan
  Entonces el DeviceRoot tiene los 70 ficheros con su hash, y una segunda Ejecución sin cambios no sube nada

Escenario: configurar el servidor, iniciar sesión y vincular
  Dado la app recién instalada y un servidor con la CA de pruebas
  Cuando el usuario escribe la dirección, confirma el servidor, inicia sesión en el WebView aislado y vincula con un código
  Entonces el Dispositivo aparece Active en el servidor con su DeviceRoot y la app no guarda la sesión de la PWA fuera del WebView

Escenario: borrado con propagate
  Dado un fichero borrado en la carpeta SAF
  Cuando se ejecuta el Job
  Entonces el Nodo está en la papelera del servidor

Escenario: borrado masivo pendiente y su notificación
  Dado un Job con 60 ficheros ya subidos y 30 borrados en el origen (más del 20 %)
  Cuando se ejecuta el Job
  Entonces los 30 Nodos siguen activos, hay un borrado pendiente de confirmación, la app muestra la notificación local y, al confirmarlo en la PWA, pasan a la papelera

Escenario: error, permiso SAF revocado
  Dado el permiso del árbol revocado con adb
  Cuando se ejecuta el Job
  Entonces el informe tiene client_source_access_lost y ningún Nodo pasa a la papelera

Escenario: tarjeta extraída
  Dado fotos en la tarjeta virtual y la tarjeta expulsada
  Cuando se ejecuta el Job de Cámara y galería
  Entonces ningún Nodo de sd-… pasa a la papelera

Escenario: permiso denegado, Dispositivo revocado
  Dado el Dispositivo revocado desde la API con la Sesión Pwa del propietario
  Cuando el motor intenta la siguiente Ejecución
  Entonces pasa a RelinkRequired, aparece la notificación y no hay peticiones en bucle

Escenario: revinculación tras relink_required
  Dado el Dispositivo en RelinkRequired (forzado con la Sesión Pwa del propietario)
  Cuando el usuario revincula con un código nuevo
  Entonces el Dispositivo es el mismo (mismo DeviceRoot), sus Jobs siguen y la siguiente Ejecución sube solo lo nuevo

Escenario: actualización a un APK de prueba
  Dado un APK de prueba firmado con la clave de la CI y publicado en el catálogo del servidor
  Cuando la app lo descarga, verifica la firma y la huella y lanza el instalador
  Entonces la versión instalada es la nueva y el estado y la credencial se conservan

Escenario: matriz de API del emulador
  Dado el job android-e2e en cada PR (API 36) y en la ejecución diaria (API 29)
  Cuando se ejecutan los escenarios anteriores en las dos
  Entonces pasan en las dos; un fallo solo en API 29 aparece como incidencia del job diario y no bloquea el PR

Escenario: protocolo no admitido
  Dado el servidor configurado para exigir el protocolo 2
  Cuando el motor hace una petición
  Entonces deja de sincronizar y avisa «Actualiza la app»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (emulador) | Los escenarios anteriores, con capturas y `logcat` como artefactos si fallan |

## Notas de diseño
- El emulador sin servicios de Google basta (sin FCM ni Play).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
