import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { Job } from '../../shared/api/backup-api';
import { DeviceApi } from '../../shared/api/device-api';

/**
 * Who the current user is for a Job. The server does not say who owns it, so the owner is whoever has its Device among
 * their own; a `?userId=` in the address, or its absence, proves nothing.
 */
@Injectable({ providedIn: 'root' })
export class RunAccess {
  private readonly devices = inject(DeviceApi);
  private readonly auth = inject(AuthService);

  superadmin(): boolean {
    return this.auth.user()?.role === 'superadmin';
  }

  async owns(job: Pick<Job, 'deviceId'>): Promise<boolean> {
    const own = await firstValueFrom(this.devices.list({ includeRevoked: true }));
    return own.some((device) => device.id === job.deviceId);
  }
}
