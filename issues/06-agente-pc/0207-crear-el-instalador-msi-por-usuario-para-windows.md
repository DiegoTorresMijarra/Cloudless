---
id: 0207
titulo: Crear el instalador MSI por usuario sin administrador para Windows
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031]
depende_de: [0195, 0203]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: **MSI por usuario sin admin** (WiX), binario .NET autocontenido; el instalador puede pedir la URL y el código; arranque al iniciar sesión con una tarea programada oculta. Ver [agente-pc.md §11.1](../../docs/modules/agente-pc.md#111-windows-msi-por-usuario).

## Alcance
- Proyecto WiX (`installers/windows/`) con `Scope="perUser"`, versión de WiX fijada ([Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), aprobada como herramienta, con revisión de su licencia; [agente-pc.md §2.5](../../docs/modules/agente-pc.md#25-dependencias-aprobadas-q94)), instalación en `%LOCALAPPDATA%\Programs\DeviceCloud Agent\`, carpeta en el `PATH` del usuario, *major upgrade*.
- Diálogo opcional de URL y código con la propiedad del código oculta (`Hidden`, `MsiHiddenProperties`); al final, `devicecloud-agent link` con el código por la **entrada estándar**, nunca en la línea de órdenes (revisión del PR #14, N11) (si falla, aviso y la instalación termina igual) y `devicecloud-agent startup enable`.
- Actualizar: parada ordenada del proceso en segundo plano (orden por la cola y espera de 30 s, propuesta local), sustitución y arranque.
- Desinstalar: parada, `startup disable`, binarios fuera; estado y credencial conservados. La casilla «Borrar también los datos del agente», que ejecuta antes `unlink`, la añade 0220.
- **Firma** (decisión del usuario U3, 2026-11-09, revisión del PR #14): el MSI se firma con minisign en la release (0209); Authenticode es opcional. Las instrucciones del instalador y de la PWA piden verificar la firma antes de ejecutarlo.
- Decidir con una prueba en el runner si basta `conhost.exe --headless` para ocultar la consola o hace falta `devicecloud-agentw` (agente-pc.md §2.1) y anotarlo en el PR.

## Fuera de alcance
- Construcción en la release (0209). Pruebas en el runner (0213, que usa este MSI).

## Criterios de aceptación
```gherkin
Escenario: instalación sin administrador
  Dado un usuario estándar de Windows sin elevación
  Cuando instala el MSI con msiexec /i … /qn SERVERURL=https://cloud.casa LINKCODE=XXXX-XXXX
  Entonces no se pide elevación, el agente queda vinculado, la tarea (o la entrada Run de Q96, confirmada) existe y el proceso en segundo plano corre sin ventana

Escenario: el código no queda en el log
  Dado la instalación anterior con registro detallado (/l*v)
  Cuando se busca el código en el log del instalador y en la línea de órdenes con la que se lanzó devicecloud-agent link
  Entonces no aparece en ninguno de los dos

Escenario: actualizar conserva el estado
  Dado el agente 1.4.2 vinculado con su índice
  Cuando se instala el MSI 1.5.0 encima
  Entonces el Dispositivo, la credencial y el índice siguen y el proceso vuelve a arrancar

Escenario: error, código inválido al instalar
  Dado un código caducado
  Cuando se instala con él
  Entonces la instalación termina, el agente queda sin vincular y el mensaje explica cómo vincular después

Escenario: permiso denegado a otro usuario
  Dado el agente instalado por "lucia"
  Cuando "pedro" inicia sesión en el mismo equipo
  Entonces no se arranca ningún agente para "pedro" ni puede leer la carpeta del agente de "lucia"

Escenario: desinstalar conservando los datos
  Dado el agente instalado
  Cuando se desinstala sin marcar la casilla
  Entonces desaparecen la tarea y los binarios y siguen la credencial y el estado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | En el runner de Windows (0213): instalar, actualizar y desinstalar en silencio con un usuario estándar contra un servidor falso |
| CI | Construcción del MSI en el job de Windows |

## Notas de diseño
- Las acciones personalizadas llaman al propio `devicecloud-agent` (sin DLL de acciones personalizadas), sin elevar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
