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

/** Visible text of the first match, with one space between text nodes (like the separate lines a user reads). */
export function text(fixture: ComponentFixture<unknown>, selector: string): string | null {
  const element = (fixture.nativeElement as HTMLElement).querySelector(selector);
  if (!element) return null;
  const walker = element.ownerDocument.createTreeWalker(element, NodeFilter.SHOW_TEXT);
  const parts: string[] = [];
  for (let node = walker.nextNode(); node; node = walker.nextNode()) parts.push(node.textContent ?? '');
  return parts.join(' ').replace(/\s+/g, ' ').trim();
}

export const settle = async (fixture: ComponentFixture<unknown>): Promise<void> => {
  await new Promise((resolve) => setTimeout(resolve, 0));
  await fixture.whenStable();
};
