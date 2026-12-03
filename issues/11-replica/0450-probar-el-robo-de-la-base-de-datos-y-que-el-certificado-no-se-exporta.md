---
id: 0450
titulo: Probar que el robo de la base de datos no da los secretos y que el certificado del anillo nunca se exporta
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0046, ADR-0042, ADR-0043, ADR-0017]
depende_de: [0331, 0419, 0443, 0448]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q133](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-23):
- el cifrado del anillo con el certificado de la instalación protege ante el robo de la base de datos, de su volumen o de un volcado;
- el certificado se puede copiar por separado, pero **nunca** va en el volcado, en los exports ni en las réplicas.

Este issue cierra la parte del antiguo riesgo residual que 0443 dejaba documentada como «con la base de datos entera, sí» y que ADR-0043 marcaba como provisional. Ver [ADR-0046](../../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md), puntos 9 y 10, [replication-s3.md §24](../../docs/modules/replication-s3.md#24-seguridad) e [identity.md §19.6](../../docs/modules/identity.md#196-volcado-exports-y-réplica).

**Por qué está en E11**: necesita el volcado de la réplica (0419) y la batería de secretos de 0443, y tiene número mayor que ambos.

## Alcance
- **Robo de la base de datos entera**: un servidor de prueba con un Destino S3 confirmado, un webhook con secreto, claves VAPID (0331) y claves de OpenIddict. Se copian sus datos de dos formas: un volcado **completo** (`pg_dump` sin exclusiones, como haría quien tiene acceso a PostgreSQL) y una copia del directorio de datos con PostgreSQL parado, como el robo del volumen. Cada copia se restaura en otra PostgreSQL y se comprueba lo siguiente:
  - **Sin el certificado**, con Data Protection configurado con otro certificado o con ninguno, no se descifran `ReplicationTargetSecret` (ni la clave maestra ni las credenciales), los secretos de `WebhookChannel`, la clave privada de `VapidKey` ni las claves de OpenIddict.
  - El Host apuntado a esa copia no arranca (`key_ring_certificate_mismatch` o `certificate_missing`).
  - **Control positivo**: con el certificado original se descifra todo. Así la prueba no pasa en vacío.
- **El certificado nunca se exporta**: con el servidor de prueba, se busca la huella SHA-1 en hexadecimal, la parte pública en DER y en Base64, la clave privada (PKCS#8 en DER y en Base64) y los bytes del PFX:
  - en un export de «servidor completo» con volcado: el disco entero, con `recovery-kit.txt` y `dump-info.json`, y el volcado convertido a SQL con `pg_restore -f -`;
  - en la réplica: el volcado `d/` descifrado con el kit y convertido a SQL, y el marcador y los metadatos descifrados;
  - en los logs, la auditoría y los avisos capturados durante esas Ejecuciones.

  La parte pública y la huella **pueden** estar en la base de datos viva (cada clave cifrada del anillo las lleva), pero el anillo está excluido del volcado. El test lo comprueba en el SQL del volcado.
- **0443**: su escenario «volcado sin secretos» no cambia. La línea que documentaba que «con la base de datos entera sí» se descifra la sustituye este issue.

## Fuera de alcance
- La generación del certificado y las comprobaciones del Host (0448).
- La regeneración tras perderlo (0449).
- El robo del host entero con el disco sin cifrar: es el riesgo residual aceptado (ADR-0046, punto 10) y no se prueba.

## Criterios de aceptación
```gherkin
Escenario: permiso denegado, base de datos robada sin el certificado
  Dado un volcado completo de la base de datos, anillo incluido, restaurado en otra PostgreSQL
  Cuando se intenta desproteger ReplicationTargetSecret, los secretos del webhook, la clave VAPID y las claves de OpenIddict con Data Protection y otro certificado
  Entonces todas las operaciones fallan y no se obtiene ningún byte de la clave maestra ni de las credenciales

Escenario: volumen robado sin el certificado
  Dado una copia del directorio de datos de PostgreSQL arrancada en otro contenedor
  Cuando un Host apunta a ella sin el certificado original
  Entonces no arranca y el mensaje dice key_ring_certificate_mismatch o certificate_missing

Escenario: control positivo
  Dado la misma copia
  Cuando se configura Data Protection con el certificado original
  Entonces se descifran la clave maestra, las credenciales, los secretos del webhook y las claves VAPID y de OpenIddict

Escenario: el certificado no está en el export
  Dado un export de servidor completo con volcado
  Cuando se busca el certificado en el disco y en el SQL del volcado
  Entonces no aparecen ni la clave privada, ni el PFX, ni la parte pública, ni la huella

Escenario: el certificado no está en la réplica
  Dado un vínculo de servidor completo replicado con volcado
  Cuando se descifran con el kit el volcado, el marcador y los metadatos y se busca el certificado
  Entonces no aparece

Escenario: el certificado no está en los logs
  Dado la captura de logs, auditoría y avisos de esas Ejecuciones y del arranque del Host
  Cuando se busca la clave privada y los bytes del PFX
  Entonces no aparecen; la huella sí puede aparecer en el log del arranque, que no es secreta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Robo de la base de datos y del volumen con PostgreSQL (Testcontainers), con y sin el certificado; búsqueda del certificado en el export, en la réplica descifrada (motor S3 local) y en lo capturado |

## Notas de diseño
- La copia del volumen se hace con el contenedor de PostgreSQL parado, copiando su directorio de datos a otro contenedor de la misma versión **(decisión local)**.
- La búsqueda reutiliza el buscador de secretos de 0443 (Base32, hexadecimal, Base64, también en mensajes de excepción) con los patrones del certificado.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
