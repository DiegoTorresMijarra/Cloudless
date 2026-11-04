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
| 6 | Lectura de marcador `.devicecloud-disk` y escritura de prueba (si el montaje no es `ro`) | | | |
| 7 | Nombres Unicode / >255 bytes / ruta larga en exFAT y NTFS | | | |
| 8 | Punto de montaje distinto por sesión (`/media/user/X`) | Una sola ruta fija dentro del contenedor | | |

## Conclusión
- Configuración de compose recomendada:
- Requisitos del host (propagación `shared`, udev/udisks2, permisos):
- Limitaciones y problemas encontrados:
- Procedimiento de despliegue (pasar a `docs/`):
