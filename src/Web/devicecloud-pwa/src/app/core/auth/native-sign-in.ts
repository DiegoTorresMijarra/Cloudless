import { Injectable } from '@angular/core';
import { UserMessage } from '../http/error-messages';

export type SignInResult =
  | { readonly outcome: 'signed_in'; readonly target: string }
  | { readonly outcome: 'cancelled' }
  | { readonly outcome: 'failed'; readonly message: UserMessage };

/** Sign in of the Android app (app-android.md section 3.3, ADR-0034). */
@Injectable({ providedIn: 'root' })
export class NativeSignIn {
  signIn(): Promise<SignInResult> {
    return Promise.resolve({ outcome: 'failed', message: { text: '', details: [] } });
  }
}
