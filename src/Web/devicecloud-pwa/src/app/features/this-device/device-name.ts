/** How long the plugin lets a Device name be. */
export const DEVICE_NAME_MAX = 60;

// The same rules as `displayable(unquoted(name))` in the plugin (LinkConfirmation.kt).
const QUOTES = /[\p{Pi}\p{Pf}"'`´＂＇｀‚‛„‟「」『』｢｣〝〞〟′″‴‵‶‷ʹʺʻʼʽ❛❜❝❞❟⹂]/gu;
const BLANK = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\p{Zs}\p{Cs}\p{Cn}\u034F\u115F\u1160\u17B4\u17B5\u2800\u3164\uFFA0]/gu;
/** Marks with nothing under them, and those past the third one of a stack. */
const LOOSE_MARKS = /(?<=^| )\p{M}+/gu;
const EXTRA_MARKS = /(\p{M}{3})\p{M}+/gu;

/** The name without what the phone drops from it, before it is cut. */
export function cleanDeviceName(text: string): string {
  return text.replace(QUOTES, '').replace(BLANK, ' ').replace(LOOSE_MARKS, '').replace(EXTRA_MARKS, '$1').replace(/ +/g, ' ').trim();
}

export function pluginDeviceName(text: string): string {
  const characters = [...cleanDeviceName(text)];
  if (characters.length <= DEVICE_NAME_MAX) return characters.join('');
  return `${characters.slice(0, DEVICE_NAME_MAX - 1).join('')}…`;
}
