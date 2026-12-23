import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Entry of the file explorer. The Espacios arrive with issue 0154. */
@Component({
  selector: 'app-files-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1 i18n>Archivos</h1>
    <p i18n class="dc-hint mt-2">Tus Espacios aparecerán aquí.</p>
  `,
})
export class FilesPage {}
