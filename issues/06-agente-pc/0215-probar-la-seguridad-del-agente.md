---
id: 0215
titulo: Probar la seguridad del agente PC
epica: E6 Agente PC
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0031, ADR-0032]
depende_de: [0205, 0209, 0212]
estado: pendiente
---

## Contexto
Amenazas que pidió atender el usuario: path traversal y escritura fuera del destino al restaurar, enlaces y *junctions*, credenciales legibles por otros usuarios, paquete falsificado, DoS al servidor por un agente defectuoso, credencial robada que lee otros Espacios. La revisión del PR #14 añadió que el agente no se copie a sí mismo (B3) y la credencial copiada a otra máquina (N3). Que una Sesión `Device` no pueda usar `/api/nodes/*` (U1) lo prueba 0217, que tiene un número mayor. Ver [agente-pc.md §14](../../docs/modules/agente-pc.md#14-seguridad).

## Alcance
- Batería de pruebas en `tests/Integration/Agent` y `tests/Agent.E2E` (Linux) con los escenarios de abajo; los de Windows se repiten en 0213 donde aplique.
- Búsqueda automática de secretos (refresh token, access token, código de vinculación) en logs, `state.db`, salida del CLI y trazas tras una sesión completa.

## Fuera de alcance
- Pruebas manuales de un instalador firmado ([Q98](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Criterios de aceptación
```gherkin
Escenario: nombres hostiles al restaurar
  Dado un servidor de pruebas que devuelve en el listado relativePath "../../.bashrc", "a/../../b" y un nombre con NUL
  Cuando se restaura en ./r
  Entonces nada se escribe fuera de ./r y esos elementos se anotan como rechazados

Escenario: enlace simbólico en el destino
  Dado ./r/Docs como enlace simbólico a /etc
  Cuando se restaura Docs en ./r
  Entonces nada se escribe en /etc y los elementos se anotan reparse_point_in_path

Escenario: credencial legible por otros
  Dado credential.json cambiado a 0644 por otro proceso del usuario
  Cuando arranca el agente
  Entonces lo corrige a 0600 y lo anota; si no puede, no arranca

Escenario: secretos fuera de los logs
  Dado una sesión con link (código por teclado), refrescos, una Ejecución y una restauración
  Cuando se buscan los secretos en el log de consola, state.db, la salida y las líneas de órdenes de los procesos
  Entonces no aparece ninguno (el log a ficheros se comprueba en 0219)

Escenario: el agente no se sube a sí mismo (B3)
  Dado un Job con el origen = la carpeta personal del usuario, que contiene la credencial, state.db y los logs del agente
  Cuando se completa una Ejecución contra el servidor en contenedor
  Entonces el árbol del servidor no contiene ninguno de esos ficheros

Escenario: credencial copiada a otra máquina (N3)
  Dado la carpeta de configuración copiada a otro equipo (otro machine-id)
  Cuando arranca el agente allí
  Entonces no hace ninguna petición con esa credencial y pide revincular

Escenario: error, paquete con firma no válida (U3)
  Dado un tar.gz de actualización con un byte cambiado
  Cuando se instala con install.sh --upgrade
  Entonces el script se niega antes de extraerlo (la firma minisign no coincide)

Escenario: el agente no satura el servidor
  Dado un servidor que responde 503 con Retry-After 30 a todo
  Cuando el agente intenta su Ejecución durante 5 minutos simulados
  Entonces nunca hay dos peticiones separadas por menos de 30 s y, tras 10 fallos seguidos, deja el Job hasta la siguiente consulta

Escenario: permiso denegado, credencial robada
  Dado la credencial del "Portátil" copiada a otro cliente
  Cuando ese cliente pide por los endpoints de restauración un Nodo del Espacio "Familia" fuera de los DeviceRoot del "Portátil"
  Entonces recibe 404 y se audita backup.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Restauración con nombres y enlaces hostiles, permisos, *backoff*, secretos |
| E2E | Credencial robada contra el servidor en contenedor; `install.sh` con un paquete alterado |

## Notas de diseño
- Los nombres hostiles se inyectan con un servidor falso porque E2 no admite `/` ni NUL en los nombres: la prueba cubre un servidor comprometido o un error futuro.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
