/** Readable name and description of each key of the catalog (settings.md section 2). The API only sends the key. */
export interface SettingText {
  readonly name: string;
  readonly description: string;
}

const text = (name: string, description: string): SettingText => ({ name, description });

export const SETTING_TEXTS: Readonly<Record<string, SettingText>> = {
  'Storage:DefaultVersioning': text(
    $localize`Versionado por defecto`,
    $localize`Versiones que se conservan en los Espacios que se creen a partir de ahora.`,
  ),
  'Storage:DefaultTrashDays': text(
    $localize`Días de papelera`,
    $localize`Días que se conserva lo enviado a la papelera en los Espacios que se creen a partir de ahora.`,
  ),
  'Storage:DefaultUserQuotaBytes': text(
    $localize`Cuota por usuario por defecto`,
    $localize`Cuota de los usuarios que se creen a partir de ahora.`,
  ),
  'Storage:Zip:MaxBytes': text($localize`Tamaño máximo de una descarga en ZIP`, $localize`Límite de lo que ocupa una carpeta que se descarga en ZIP.`),
  'Storage:Zip:MaxFiles': text($localize`Ficheros máximos de una descarga en ZIP`, $localize`Límite de ficheros de una carpeta que se descarga en ZIP.`),
  'Identity:LockoutDuration': text($localize`Duración del bloqueo`, $localize`Tiempo que dura el bloqueo tras demasiados intentos fallidos.`),
  'Identity:AccountLockoutThresholdInternet': text(
    $localize`Intentos fallidos desde Internet`,
    $localize`Intentos fallidos que bloquean una cuenta cuando llegan de varias direcciones de Internet.`,
  ),
  'Ingest:MaxFileBytes': text($localize`Tamaño máximo de fichero`, $localize`Fichero más grande que se admite en una subida nueva.`),
  'Ingest:MaxPatchBytes': text($localize`Tamaño de trozo`, $localize`Tamaño máximo de cada petición de una subida.`),
  'Ingest:UploadInactivityExpiry': text($localize`Caducidad de una subida parada`, $localize`Tiempo sin actividad tras el que se descarta una subida sin terminar.`),
  'Ingest:MaxConcurrentPatchesPerDevice': text($localize`Trozos simultáneos por Dispositivo`, $localize`Peticiones de subida que un Dispositivo puede enviar a la vez.`),
  'Ingest:MaxOpenUploadsPerDevice': text($localize`Subidas abiertas por Dispositivo`, $localize`Subidas sin terminar que puede tener un Dispositivo.`),
  'Ingest:MaxStagedBytesPerDevice': text($localize`Espacio temporal por Dispositivo`, $localize`Lo que pueden ocupar las subidas sin terminar de un Dispositivo.`),
  'Ingest:MaxConcurrentPatchesPerUser': text($localize`Trozos simultáneos por usuario`, $localize`Peticiones de subida que un usuario puede enviar a la vez desde la web.`),
  'Ingest:MaxOpenUploadsPerUser': text($localize`Subidas abiertas por usuario`, $localize`Subidas sin terminar que puede tener un usuario desde la web.`),
  'Ingest:MaxStagedBytesPerUser': text($localize`Espacio temporal por usuario`, $localize`Lo que pueden ocupar las subidas web sin terminar de un usuario.`),
  'Backup:MassDeletionMaxFiles': text($localize`Borrado masivo: ficheros`, $localize`Número de ficheros borrados a partir del cual un backup se considera un borrado masivo.`),
  'Backup:MassDeletionMaxPercent': text($localize`Borrado masivo: porcentaje`, $localize`Porcentaje de ficheros borrados a partir del cual un backup se considera un borrado masivo.`),
  'Backup:MassDeletionMinSourceFiles': text($localize`Borrado masivo: ficheros mínimos`, $localize`Con menos ficheros en el origen no se aplica el porcentaje de borrado masivo.`),
};
