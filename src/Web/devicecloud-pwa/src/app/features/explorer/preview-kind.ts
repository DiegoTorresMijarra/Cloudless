export type PreviewKind = 'image' | 'video' | 'audio' | 'pdf' | 'download';

/** What to show for the `contentType` of a ticket (pwa.md section 7): the server decides it, never the name. */
export function previewKind(_contentType: string): PreviewKind {
  return 'download';
}
