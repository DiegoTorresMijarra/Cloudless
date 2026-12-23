/** Readable name and description of each key of the catalog (settings.md section 2). The API only sends the key. */
export interface SettingText {
  readonly name: string;
  readonly description: string;
}

export const SETTING_TEXTS: Readonly<Record<string, SettingText>> = {};
