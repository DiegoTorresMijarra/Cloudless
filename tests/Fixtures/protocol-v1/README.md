# Muestras del protocolo de backup v1

JSON compartido entre el servidor (.NET) y la app Android (Kotlin). Lo genera `tests/Unit/ProtocolSamples/` a partir de `DeviceCloud.Contracts`; **no se edita a mano**.

- Un fichero por mensaje: una lista de casos (cada valor de cada enumeración y cada opcional, presente y ausente). Los mismos nombres, fechas y escapes que en el cable; la única diferencia es el sangrado.
- `problems.json`: respuestas de error, con `code`, `status`, `contentType`, `headers` y `body`. Un código puede aparecer más de una vez si tiene varias formas.
- `constants.json`: cabeceras, códigos, claves de metadatos tus y versión del protocolo que el cliente repite.

La prueba falla si un fichero no coincide, si sobra un fichero o si un DTO, valor de enumeración, opcional o código de error no tiene muestra.

## Origen y réplicas

- `upload-status.json` y `upload-finalize.json` salen de los endpoints del servidor (con casos de uso falsos). `DeviceCloud.Client` lee el estado con `UploadStatusDto`, que ignora `finalName` e `isCurrent` (Kotlin ignora los campos desconocidos); de `finalize` no lee el cuerpo.
- `device-unlink.json`: casos `{request, status, body}`. La petición es el `UnlinkDeviceRequest` del servidor; la app envía `{revoke}`.

Estas muestras son **réplicas** escritas en la prueba: un cambio en producción no las hace fallar.

- El `426 protocol_unsupported`, el `429 rate_limited` y el `403 device_session_required` de las rutas de backup (`problems.json`).
- En los errores tus y de subidas, el cuerpo lo escribe el servidor, pero el código HTTP y `Retry-After` los pone la prueba.
- El `204` sin cuerpo de la desvinculación.

## Regenerar

Tras cambiar un contrato (y su documento), regenerar y revisar el diff:

```bash
DEVICECLOUD_REGENERATE_PROTOCOL_SAMPLES=1 dotnet test tests/Unit -c Release --filter "FullyQualifiedName~ProtocolSamples."
```

En PowerShell: `$env:DEVICECLOUD_REGENERATE_PROTOCOL_SAMPLES = "1"` antes de `dotnet test` (y quitarla después).
