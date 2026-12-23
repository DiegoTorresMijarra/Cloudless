import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/files/:nodeId/search?q=`: the elements under a folder whose name contains the term. */
@Component({
  selector: 'app-search-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class SearchPage {}
