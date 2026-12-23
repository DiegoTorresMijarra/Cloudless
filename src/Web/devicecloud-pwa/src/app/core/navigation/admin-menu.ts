import { Me } from '../../shared/api/identity-api';

export interface MenuEntry {
  readonly label: string;
  readonly link: string;
  readonly description: string;
}

/** Administration pages offered to a role (pwa.md section 3); the server is the one that denies. */
export function adminMenu(_role: Me['role'] | undefined): readonly MenuEntry[] {
  return [];
}
