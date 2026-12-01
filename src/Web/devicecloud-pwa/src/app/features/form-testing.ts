/* Helpers for the page specs. Not imported by application code. */
import { ComponentFixture } from '@angular/core/testing';

export function type(fixture: ComponentFixture<unknown>, selector: string, value: string): void {
  const input = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(selector);
  if (!input) throw new Error(`No input ${selector}`);
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

export function submit(fixture: ComponentFixture<unknown>): void {
  const form = (fixture.nativeElement as HTMLElement).querySelector('form');
  if (!form) throw new Error('No form');
  form.dispatchEvent(new Event('submit'));
}

export function text(fixture: ComponentFixture<unknown>, selector: string): string | null {
  return (fixture.nativeElement as HTMLElement).querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
}

export const settle = async (fixture: ComponentFixture<unknown>): Promise<void> => {
  await new Promise((resolve) => setTimeout(resolve, 0));
  await fixture.whenStable();
};
