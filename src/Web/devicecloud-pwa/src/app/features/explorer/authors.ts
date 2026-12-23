import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { Author } from '../../shared/api/content-api';
import { DeviceApi } from '../../shared/api/device-api';
import { DirectoryApi } from '../../shared/api/directory-api';
import { TokenApi } from '../../shared/api/token-api';

export interface AuthorNames {
  readonly users: ReadonlyMap<string, string>;
  readonly devices: ReadonlyMap<string, string>;
  /** Visible prefix of each Token. */
  readonly tokens: ReadonlyMap<string, string>;
}

/** Who did it, from what the API gives: the User, plus their Device or Token. */
export function authorLabel(author: Author | null, names: AuthorNames): string {
  if (author === null) return $localize`Autor desconocido`;
  const user = names.users.get(author.userId) ?? $localize`Usuario desconocido`;
  if (author.type === 'device') {
    return `${user} · ${names.devices.get(author.id) ?? $localize`un Dispositivo`}`;
  }
  if (author.type === 'token') {
    const prefix = names.tokens.get(author.id);
    return `${user} · ${prefix === undefined ? $localize`un Token` : $localize`Token ${prefix}:prefix:`}`;
  }
  return user;
}

/**
 * The names behind the ids of an Author. Devices and Tokens are only those of the caller: asking for
 * another user's would be refused and audited.
 */
@Injectable({ providedIn: 'root' })
export class Authors {
  private readonly directory = inject(DirectoryApi);
  private readonly deviceApi = inject(DeviceApi);
  private readonly tokenApi = inject(TokenApi);
  private readonly auth = inject(AuthService);

  async names(): Promise<AuthorNames> {
    const none = () => [];
    const [users, devices, tokens] = await Promise.all([
      firstValueFrom(this.directory.users()).catch(none),
      firstValueFrom(this.deviceApi.list({ includeRevoked: true })).catch(none),
      firstValueFrom(this.tokenApi.list({ includeRevoked: true })).catch(none),
    ]);
    const names = new Map(users.map((user) => [user.id, user.displayName || user.name] as const));
    // The directory is cut at fifty users: the caller is always known.
    const me = this.auth.user();
    if (me && !names.has(me.id)) names.set(me.id, me.displayName);
    return {
      users: names,
      devices: new Map(devices.map((device) => [device.id, device.name])),
      tokens: new Map(tokens.map((token) => [token.id, token.prefix])),
    };
  }
}
