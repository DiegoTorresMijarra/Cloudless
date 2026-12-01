import { ApiError } from './api-error';

/** Text shown to the user for a failed operation, plus one line per detail (for example each password rule). */
export interface UserMessage {
  readonly text: string;
  readonly details: readonly string[];
}

export function describeError(_error: ApiError): UserMessage {
  return { text: '', details: [] };
}
