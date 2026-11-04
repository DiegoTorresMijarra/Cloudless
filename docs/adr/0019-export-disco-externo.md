# ADR-0019: Export a disco externo (PC o servidor) para recuperación ante desastre

- Estado: Propuesto
- Fecha: 2026-11-04

## Contexto y problema
Requisito añadido: poder exportar a un disco que se conecta al PC o al propio servidor, para conservar los ficheros si el servidor muere. Con [ADR-0004](0004-versionado-en-dominio-cas.md) el almacén es CAS y depende de la BD, así que una copia del bucket físico **no sirve** por sí sola.

## Opciones consideradas
1. Copiar el volumen del motor S3 + dump de BD (solo restaurable con la app).
2. **Árbol legible** (versión actual) + carpeta de metadatos con versiones y dump de BD.
3. Repositorio de backup tipo restic (eficiente, pero ilegible sin herramienta).

## Decisión
Opción 2, como un destino más de [ADR-0015](0015-replica-nube-externa.md) (`LocalDisk`):

```
DeviceCloud-Export/
  .devicecloud-target.json     # id del destino (reconoce el disco al reconectarlo)
  .devicecloud/
    manifest.sqlite            # árbol, versiones, hashes, ACL, fecha de export
    db-dump/                   # dump de PostgreSQL (modo DR)
    versions/{hh}/{hash}       # versiones anteriores en CAS (opcional)
    recovery-kit.txt           # instrucciones de restauración (sin secretos)
  <Espacio>/<árbol legible con la versión actual>
```

- **Alcance y nivel configurables en cada export** (todas las combinaciones son válidas):
  - **Alcance**: servidor completo, uno o varios espacios, o una **selección de carpetas y ficheros**.
  - **Versiones**: solo la versión actual, o la actual + versiones anteriores (`versions/`).
  - **Dump de BD**: solo disponible con alcance "servidor completo"; es lo que permite reconstruir un servidor tal cual (usuarios, ACL, jobs).
  - Con alcance parcial, `manifest.sqlite` guarda los metadatos de lo exportado (árbol, versiones, hashes) y se puede reimportar en cualquier servidor conservando el historial.
  - Cada disco registrado tiene un **perfil por defecto** (alcance + versiones + dump) y cada ejecución manual puede sobrescribirlo.
- **Dónde se conecta el disco**:
  - **Servidor**: montaje del host con propagación `rslave` dentro del contenedor (p. ej. `/media`); el servidor detecta el marcador.
  - **PC**: el agente PC ([ADR-0011](0011-agente-pc-worker-service.md)) detecta el volumen y descarga del servidor.
- **Disparo configurable por disco**: manual (PWA o MCP), al conectar el disco, o programado (se ejecuta en la siguiente ventana en la que el disco esté conectado).
- **Incremental** por hash contra `manifest.sqlite`; los ficheros borrados en el servidor se mueven en el disco a `.devicecloud/trash/` (no se borran) salvo que se configure lo contrario.
- **Verificación** al terminar (re-hash completo o por muestreo) e informe en la PWA.
- **Restauración**:
  - Export de servidor completo con dump → se reconstruye el servidor tal cual.
  - Export parcial con versiones → se importa con su historial a un espacio.
  - Export solo de versión actual → se importa como ingesta normal.
- Recomendaciones de formato: exFAT/NTFS para legibilidad entre Windows y Linux (atención a nombres y longitudes de ruta); ext4 para discos solo del servidor. Cifrado de volumen recomendado ([ADR-0014](0014-cifrado.md)).

## Consecuencias
- Positivas: sobrevive a la muerte del servidor y de la app; se abre en cualquier PC.
- Negativas: los nombres con caracteres no válidos en el sistema de ficheros destino se codifican y se registran en el manifiesto; el disco legible ocupa más que el CAS (sin deduplicación en el árbol, aunque sí en `versions/`).
