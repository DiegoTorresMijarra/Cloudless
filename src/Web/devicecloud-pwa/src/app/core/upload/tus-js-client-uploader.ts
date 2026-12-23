import { type HttpStack } from 'tus-js-client';
import { Transfer, TransferRequest, TusUploader } from './tus-uploader';

/** The only file that imports `tus-js-client` (ADR-0030). */
export class TusJsClientUploader implements TusUploader {
  constructor(readonly httpStack?: HttpStack) {}

  create(_request: TransferRequest): Transfer {
    return { start: () => {}, stop: () => {} };
  }
}
