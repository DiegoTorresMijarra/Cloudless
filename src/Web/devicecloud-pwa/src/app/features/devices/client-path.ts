/** Mirrors `ClientPathRule` of the server (backup.md 14.3, Q100): the shared table of tests keeps both the same. */
export type ClientPathProblem = 'network_path_not_supported' | 'invalid_format';

const MAX_LENGTH = 1024;

const isSeparator = (c: string): boolean => c === '\\' || c === '/';

/** `\\server\…` or `//server/…`; the device namespaces `\\?\` and `\\.\` are a format error instead. */
function isNetworkPath(path: string): boolean {
  if (path.length < 2 || !isSeparator(path[0]) || !isSeparator(path[1])) return false;
  const namespace = path.length > 2 && (path[2] === '?' || path[2] === '.') && (path.length === 3 || isSeparator(path[3]));
  return !namespace;
}

function isWellFormed(path: string, platform: string): boolean {
  // eslint-disable-next-line no-control-regex
  if (path.length < 1 || path.length > MAX_LENGTH || /[\u0000-\u001f\u007f-\u009f]/.test(path)) return false;
  const segments = path.split(platform === 'windows' ? /[\\/]/ : '/');
  if (segments.some((s) => s === '.' || s === '..')) return false;
  if (platform === 'windows') return /^[A-Za-z]:[\\/]/.test(path) && !/[<>"|?*:]/.test(path.slice(2));
  if (platform === 'android') return path.startsWith('/') || (path.startsWith('content://') && path.length > 'content://'.length);
  return path.startsWith('/');
}

export function clientPathProblem(path: string, platform: string): ClientPathProblem | null {
  if (platform === 'windows' && isNetworkPath(path)) return 'network_path_not_supported';
  return isWellFormed(path, platform) ? null : 'invalid_format';
}

export const GALLERY_URI = 'content://media/external/file';

/** A source of the phone in words; a path typed by hand or chosen as a path is its own label. */
export function sourceLabel(clientPath: string): string {
  if (clientPath === GALLERY_URI) return $localize`Cámara y galería`;
  if (!clientPath.startsWith('content://')) return clientPath;
  const id = /\/(?:document|tree)\/([^/]+)$/.exec(clientPath)?.[1] ?? '';
  try {
    const [, volume, path] = /^([^:]+):(.*)$/.exec(decodeURIComponent(id)) ?? [];
    if (volume) {
      const root = volume === 'primary' ? $localize`Almacenamiento interno` : volume;
      return path ? `${root}/${path}` : root;
    }
  } catch {
    // Not a document id of the device storage: said in general below.
  }
  return $localize`Carpeta o fichero elegido en el móvil`;
}
