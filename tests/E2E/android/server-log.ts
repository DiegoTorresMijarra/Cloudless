/** The request log of the server over TLS, which is how the phone and the specs reach it. */
export const requestsIn = (log: string): string[] =>
  [...log.matchAll(/Request starting HTTP\/[\d.]+ (\w+) https:\/\/localhost:\d+(\/[^ ?"]*)/g)].map((m) => `${m[1]} ${m[2]}`);

/** `METHOD path status` of each request answered. */
export const answersIn = (log: string): string[] =>
  [...log.matchAll(/Request finished HTTP\/[\d.]+ (\w+) https:\/\/localhost:\d+(\/[^ ?"]*)\S* - (\d{3}) /g)].map((m) => `${m[1]} ${m[2]} ${m[3]}`);
