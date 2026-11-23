---
id: 0446
titulo: Probar de extremo a extremo la réplica en la PWA contra el motor local
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0027, ADR-0044]
depende_de: [0014, 0440, 0441, 0442]
estado: pendiente
---

## Contexto
ADR-0017: E2E con Playwright sobre la PWA. El proveedor es el motor S3 local, nunca uno real (decisión del usuario).

## Alcance
- Playwright con la imagen del servidor y el motor S3 local: alta con test de conexión, contraseña, kit (descarga y confirmación), vínculo diario, «Replicar ahora», informe, borrar un fichero en el servidor y verlo en la papelera remota, restaurarlo desde el explorador de la réplica (como superadmin y como la usuaria dueña de la carpeta, con `read` y `restore`), conectar la misma réplica en solo lectura desde otro servidor, panel de salud con un fallo provocado (credenciales cambiadas en el motor) y el aviso en el centro de avisos.
- Comprobación de que el kit no queda en el almacenamiento del navegador.
- axe en las pantallas nuevas, tema claro y oscuro.

## Fuera de alcance
- Reconstrucción (0431).

## Criterios de aceptación
```gherkin
Escenario: recorrido completo
  Dado un servidor con un Espacio con ficheros y el motor S3 local
  Cuando el superadmin hace el recorrido descrito
  Entonces cada paso termina como se espera y el fichero restaurado coincide con el original

Escenario: accesibilidad
  Cuando se pasa axe por las pantallas de la réplica
  Entonces no hay infracciones serious ni critical

Escenario: permiso denegado
  Dado un usuario user en la PWA
  Cuando intenta abrir /replicas
  Entonces ve «No tienes acceso»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Playwright |

## Notas de diseño
- Mismo armazón que 0395.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
