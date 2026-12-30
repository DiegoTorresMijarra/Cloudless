import { TokenAction } from '../api/token-api';

export interface GrantActionGroup {
  readonly label: string;
  readonly actions: readonly TokenAction[];
}

export const GRANT_ACTION_GROUPS: readonly GrantActionGroup[] = [];
