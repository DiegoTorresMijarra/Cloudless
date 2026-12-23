/** Skeleton (issue 0169): mirrors `ClientPathRule` of the server. */
export type ClientPathProblem = 'network_path_not_supported' | 'invalid_format';

export function clientPathProblem(path: string, platform: string): ClientPathProblem | null {
  return path && platform ? null : null;
}
