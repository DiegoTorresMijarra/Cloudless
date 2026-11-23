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
ADR-0017, capa «Recuperación»: servidor muerto → servidor nuevo restaurado desde el disco de export. Arquitectura §7: procedimiento documentado y probado. Ver [replication.md §8](../../docs/modules/replication.md#8-reconstrucción-del-servidor). **Excepción de orden** (revisión del PR #22): se implementa después de **0398**, que tiene número mayor porque sale de dividir 0372 sin renumerar; su dependencia no se declara aquí para respetar la regla de números menores.

## Alcance
- Test E2E con la imagen del servidor (0012) y Testcontainers: servidor A con usuarios, grupos, ACL, Espacios, Versiones, papelera, Jobs, **un Dispositivo vinculado**, un Token, un webhook, ajustes y un Destino del servidor → export completo con volcado y Versiones «todas» a un directorio compartido → servidor B vacío → `restore-from-export` → comprobaciones.
- Comprobaciones: mismos usuarios, árbol, Versiones con su contenido y hash, ACL, Jobs y ajustes; **ninguna contraseña antigua vale**; el superadmin entra con `identity recover`, emite una Invitación `PasswordReset` y el usuario entra con la contraseña nueva; Token, Sesiones y Dispositivo inválidos (el Dispositivo en `relink_required` con `CredentialId` nulo, y se revincula sobre el mismo `Device`); webhook desactivado; Destinos `Disabled(server_restored)`; búsqueda en todo el disco de los secretos conocidos del servidor A (claves, refresh tokens, hashes Argon2id, secreto del webhook, refresh del Dispositivo): ninguno aparece.
- Variantes: «solo la Versión actual» (informe con Versiones descartadas); comando **cortado y reanudado**; `--new-instance-id`.
- `docs/setup/recuperacion-desde-export.md`: el procedimiento paso a paso, igual que `recovery-kit.txt` (incluidos `identity recover`, las Invitaciones `PasswordReset`, reactivar los Destinos, repetir el comando si se corta y `--new-instance-id`).

## Fuera de alcance
- Disco USB real (0397).

## Criterios de aceptación
```gherkin
Escenario: servidor reconstruido
  Dado un export completo con volcado del servidor A
  Cuando se restaura en el servidor B vacío y el superadmin emite a "ana" una Invitación PasswordReset
  Entonces "ana" fija su contraseña, inicia sesión en B y ve sus ficheros con el mismo contenido y sus Versiones anteriores

Escenario: sin secretos ni contraseñas en el disco
  Cuando se buscan en el disco los secretos y los hashes de contraseña conocidos del servidor A
  Entonces no aparece ninguno

Escenario: Dispositivo vinculado
  Dado el portátil de "ana" vinculado en A
  Cuando presenta su refresh token a B
  Entonces recibe invalid_grant, "ana" lo ve en relink_required y lo revincula sobre el mismo Device

Escenario: restauración cortada
  Dado el comando interrumpido durante la importación de Blobs
  Cuando se repite
  Entonces termina sin exigir el destino vacío y el resultado es el mismo

Escenario: permiso denegado, contraseña antigua
  Cuando "ana" usa su contraseña de A en B
  Entonces 401 invalid_credentials

Escenario: error, servidor B con datos
  Dado el servidor B ya inicializado y sin progreso de restauración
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
