/**
 * Makes a text chosen by a third party (for example the name of an OAuth client) safe to show next to our own texts:
 * format characters (bidirectional overrides included) and control characters are removed, line breaks and runs of
 * spaces become one space, and it is cut by graphemes. The code points are capped too, so that a few graphemes made of
 * thousands of combining marks cannot overflow the page. The result is still plain text: show it by interpolation.
 */
export function untrustedText(value: string, maxGraphemes: number): string {
  const clean = value
    // The whole tag block, also the code points with no character assigned.
    .replace(/[\p{Cf}\u{E0000}-\u{E007F}]/gu, '')
    .replace(/\s+/g, ' ')
    .replace(/\p{Cc}/gu, '')
    .trim();
  const maxCodePoints = maxGraphemes * 4;
  let result = '';
  let graphemes = 0;
  let codePoints = 0;
  for (const { segment } of new Intl.Segmenter('es').segment(clean)) {
    codePoints += [...segment].length;
    if (++graphemes > maxGraphemes || codePoints > maxCodePoints) return `${result.trimEnd()}…`;
    result += segment;
  }
  return result;
}

/** Someone else's text between quotes, as `DisplayText.Quote` of the server does. */
export function quoted(value: string, maxGraphemes = Infinity): string {
  return `«${untrustedText(value, maxGraphemes).replaceAll('«', '‹').replaceAll('»', '›')}»`;
}
