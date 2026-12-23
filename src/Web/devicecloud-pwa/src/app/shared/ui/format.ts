import { Pipe, PipeTransform } from '@angular/core';

const UNITS = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'] as const;
const sizeFormat = new Intl.NumberFormat('es-ES', { maximumFractionDigits: 1 });
const dateFormat = new Intl.DateTimeFormat('es-ES', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  hour: 'numeric',
  minute: '2-digit',
});

/** Size in units of 1024, with at most one decimal: `1,5 KB`. */
export function formatBytes(bytes: number): string {
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < UNITS.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${sizeFormat.format(value)} ${UNITS[unit]}`;
}

/** Local date and time: `5 mar 2026, 9:07`. */
export function formatDateTime(value: string | Date): string {
  return dateFormat.format(typeof value === 'string' ? new Date(value) : value);
}

@Pipe({ name: 'dcBytes' })
export class BytesPipe implements PipeTransform {
  transform(bytes: number): string {
    return formatBytes(bytes);
  }
}

@Pipe({ name: 'dcDate' })
export class DateTimePipe implements PipeTransform {
  transform(value: string | Date): string {
    return formatDateTime(value);
  }
}
