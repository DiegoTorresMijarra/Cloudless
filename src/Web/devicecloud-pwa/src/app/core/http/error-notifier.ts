import { Injectable } from '@angular/core';

@Injectable({ providedIn: 'root' })
export class ErrorNotifier {
  notify(error: unknown): void {}
}
