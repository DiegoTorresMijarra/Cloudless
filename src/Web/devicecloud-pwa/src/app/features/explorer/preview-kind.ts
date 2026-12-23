export type PreviewKind = 'image' | 'video' | 'audio' | 'pdf' | 'download';

const IMAGES = new Set(['image/jpeg', 'image/png', 'image/webp']);

/** What to show for the `contentType` of a ticket (pwa.md section 7): the server decides it, never the name. */
export function previewKind(contentType: string): PreviewKind {
  if (IMAGES.has(contentType)) return 'image';
  if (contentType.startsWith('video/')) return 'video';
  if (contentType.startsWith('audio/')) return 'audio';
  return contentType === 'application/pdf' ? 'pdf' : 'download';
}
