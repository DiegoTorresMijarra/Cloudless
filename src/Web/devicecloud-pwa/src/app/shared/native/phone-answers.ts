import { DestroyRef, inject } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';
import { MediaAccessResult, MissingPermission } from './bridge';

/** False once the component is gone or the person leaves: what the phone answers then is dropped. */
export function injectStillHere(): () => boolean {
  let here = true;
  const stop = inject(AuthService).onPersonGone(() => (here = false));
  inject(DestroyRef).onDestroy(() => {
    here = false;
    stop();
  });
  return () => here;
}

const MISSING: Partial<Record<MissingPermission, string>> = {
  media: $localize`Hace falta el permiso para ver las fotos y los vídeos.`,
  media_location: $localize`Falta el permiso de ubicación de las fotos: sin él, «Cámara y galería» no se copia.`,
  media_partial: $localize`Solo has dado acceso a algunas fotos y vídeos: solo se copiarían las elegidas.`,
};

/** What is left to grant after the media dialog, and where to do it once Android no longer asks. */
export function mediaNotes({ missingPermissions, blocked }: MediaAccessResult): string[] {
  const notes = missingPermissions.flatMap((permission) => MISSING[permission] ?? []);
  if (blocked) notes.push($localize`Android ya no vuelve a preguntar: concédelo en Ajustes > Aplicaciones > Device Cloud > Permisos.`);
  return notes;
}
