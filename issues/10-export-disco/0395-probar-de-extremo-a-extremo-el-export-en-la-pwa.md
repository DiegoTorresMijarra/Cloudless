---
id: 0395
titulo: Probar de extremo a extremo el export en la PWA con Playwright
epica: E10 Export a disco externo
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0027, ADR-0019]
depende_de: [0014, 0390]
estado: pendiente
---

## Contexto
ADR-0017, capa «E2E web». Pantallas de [pwa.md §18](../../docs/modules/pwa.md#18-ampliaciones-de-e10).

## Alcance
- Playwright contra el servidor en contenedor con un `tmpfs` bajo `MountRoot`: el superadmin registra el disco del servidor con volcado (aviso y contraseña), lanza el export, ve el informe y el panel de salud; un usuario registra un disco de su PC (con un agente simulado que informa volúmenes) y ve su informe; un usuario normal no ve la opción del servidor.
- axe en cada pantalla, tema claro y oscuro.

## Fuera de alcance
- Agente real (0394).

## Criterios de aceptación
```gherkin
Escenario: superadmin con volcado
  Cuando el superadmin registra el disco con volcado, acepta el aviso e introduce su contraseña
  Entonces el Destino queda Conectado y tras «Exportar ahora» el informe dice Completado con el volcado incluido

Escenario: usuario con su PC
  Cuando "ana" registra el disco de su portátil con "Fotos"
  Entonces lo ve Pendiente de marcador hasta que el agente simulado lo confirma

Escenario: permiso denegado, usuario y servidor
  Cuando "luis" abre /exports/new
  Entonces no ve «Disco del servidor»

Escenario: error, contraseña incorrecta
  Cuando el superadmin introduce mal su contraseña
  Entonces ve el error y el Destino no se crea
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E web | Los escenarios con Playwright y axe |

## Notas de diseño
- Usa la base de E2E de 0014.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
