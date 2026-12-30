import { AuthService } from './auth.service';

/**
 * Call before asking for something shown only once (a link, a secret, a code). The returned function says whether the
 * person who asked is still the one here: a late answer is not for whoever came after, nor for the login screen.
 */
export function samePerson(auth: AuthService): () => boolean {
  const asker = auth.user()?.id;
  return () => auth.user()?.id === asker;
}
