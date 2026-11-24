# S4 - Resultados (rellenar en el portátil real)

| Campo | Valor |
|---|---|
| Fecha | |
| Distribución / kernel (`uname -r`) | |
| Docker (`docker version`) | |
| Rootless | sí / no |
| Disco (modelo, FS: exFAT / NTFS / ext4) | |
| Punto de montaje del host (udisks2: `/media/$USER/<label>` o `/run/media/...`) | |

## Propagación en el host
Salida de `./check-host.sh`:
```
(pegar)
```

## Pruebas
| # | Prueba | Esperado | Obtenido | OK |
|---|---|---|---|---|
| 1 | Contenedor arrancado con el disco ya conectado | El disco es visible en `/media` | | |
| 2 | Conectar el disco con el contenedor ya en marcha (hot-plug) | Aparece en menos de 5 s sin reiniciar | | |
| 3 | Desconectar con `umount`/expulsar | Desaparece del contenedor; sin `Device or resource busy` | | |
| 4 | Retirar el cable sin expulsar | Se anota el comportamiento (E/S colgada, errores) | | |
| 5 | Dos discos a la vez | Ambos visibles | | |
| 6 | Montaje de lectura y escritura: leer el marcador `DeviceCloud-Export/.devicecloud-target.json` y, desde el contenedor, crear, modificar y borrar un fichero en el disco (README, paso 4) | El marcador se lee; cada cambio se ve en el host y persiste tras desmontar y volver a montar el disco; ningún error `Read-only file system` | | |
| 7 | Nombres Unicode / >255 bytes / ruta larga en exFAT y NTFS | | | |
| 8 | Punto de montaje distinto por sesión (`/media/user/X`) | Una sola ruta fija dentro del contenedor | | |

## Identidad del sistema de ficheros (`fsUuid`)
El servidor identifica un disco por su `fsUuid` (U3 de E10, replication.md §9.1); sin él, usa una identidad de reserva (tipo y tamaño) y los Destinos del servidor **no tienen disparo «al conectar»**. Anota, para cada sistema de ficheros probado (exFAT, NTFS, ext4), qué obtiene el contenedor del servidor:

| Sistema de ficheros | UUID con `blkid` en el host | UUID en `/proc/self/mountinfo` del contenedor (¿aparece?) | `/dev/disk/by-uuid` montado en solo lectura en el contenedor | ¿El contenedor puede obtener el `fsUuid`? (sí / no / cómo) |
|---|---|---|---|---|
| exFAT | | | | |
| NTFS | | | | |
| ext4 | | | | |

- Mecanismo recomendado para el contenedor (montaje extra de `/dev/disk/by-uuid`, `libudev`, otro):
- ¿El UUID cambia al reformatear o al expulsar y reconectar? (debe ser estable):
- Conclusión para el disparo «al conectar» del servidor (disponible / no disponible):

## Conclusión
- Configuración de compose recomendada:
- Requisitos del host (propagación `shared`, udev/udisks2, permisos):
- Limitaciones y problemas encontrados:
- Procedimiento de despliegue (pasar a `docs/`):
