import { describeBridgeError } from '../../core/http/error-messages';
import { bridgeErrorCode, bridgeErrorData } from '../../shared/native/bridge';

/** An installed app older than the PWA does not have the newer methods: say what to do instead of the code. */
export function actionError(failure: unknown): string {
  const code = bridgeErrorCode(failure);
  return code === 'UNIMPLEMENTED' || code === 'bridge_unsupported'
    ? $localize`Esta versión de la app no puede hacerlo: actualiza la app.`
    : describeBridgeError(code, bridgeErrorData(failure));
}
