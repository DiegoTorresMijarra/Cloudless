---
id: 0373
titulo: Probar de extremo a extremo la reconstrucción del servidor desde el disco y documentar el procedimiento
epica: E10 Export a disco externo
tipo: test
tamaño: M
adrs: [ADR-0042, ADR-0017, ADR-0019]
depende_de: [0012, 0369, 0372]
estado: pendiente
---

## Contexto
ADR-0017, capa «Recuperación»: servidor muerto → servidor nuevo restaurado desde el disco de export. Arquitectura §7: procedimiento documentado y probado. Ver [replication.md §8](../../docs/modules/replication.md#8-reconstrucción-del-servidor).

## Alcance
- Test E2E con la imagen del servidor (0012) y Testcontainers: servidor A con usuarios, grupos, ACL, Espacios, Versiones, papelera, Jobs, un Dispositivo, un Token, un webhook y ajustes → export completo con volcado y Versiones «todas» a un directorio compartido → servidor B vacío → `restore-from-export` → comprobaciones.
- Comprobaciones: mismos usuarios (inician sesión con su contraseña), árbol, Versiones con su contenido y hash, ACL, Jobs y ajustes; Token, Sesiones y Dispositivo inválidos; webhook desactivado; búsqueda en todo el disco de los secretos conocidos del servidor A (claves, refresh tokens, secreto del webhook, token del Dispositivo): ninguno aparece.
- Variante con «solo la Versión actual» (informe con Versiones descartadas).
- `docs/setup/recuperacion-desde-export.md`: el procedimiento paso a paso (igual que `recovery-kit.txt`).

## Fuera de alcance
- Disco USB real (0397).

## Criterios de aceptación
```gherkin
Escenario: servidor reconstruido
  Dado un export completo con volcado del servidor A
  Cuando se restaura en el servidor B vacío
  Entonces "ana" inicia sesión en B y ve sus ficheros con el mismo contenido y sus Versiones anteriores

Escenario: sin secretos en el disco
  Cuando se buscan en el disco los secretos conocidos del servidor A
  Entonces no aparece ninguno

Escenario: permiso denegado, credenciales antiguas
  Cuando el Dispositivo de A usa su refresh token contra B
  Entonces recibe invalid_grant y su dueño ve que tiene que revincularlo

Escenario: error, servidor B con datos
  Dado el servidor B ya inicializado
  Cuando se ejecuta la restauración
  Entonces falla con restore_target_not_empty
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (Recuperación) | Los escenarios con contenedores reales |

## Notas de diseño
- Se ejecuta en la CI en la etapa de E2E (es lento).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
