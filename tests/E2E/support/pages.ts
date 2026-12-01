import { expect, type Page } from '@playwright/test';

/** Fills the login form that is already on screen and submits it. */
export async function submitLogin(page: Page, userName: string, password: string): Promise<void> {
  await page.getByLabel('Nombre de usuario').fill(userName);
  await page.getByLabel('Contraseña', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar' }).click();
}

/** Logs in from /login and waits until the shell shows the user (Authorization Code + PKCE done). */
export async function login(page: Page, userName: string, password: string): Promise<void> {
  await page.goto('/login');
  await submitLogin(page, userName, password);
  await expect(page.getByTestId('user-display-name')).not.toBeEmpty();
}

/** Body of a request as form fields (the token endpoint uses application/x-www-form-urlencoded). */
export function formFields(body: string | null): URLSearchParams {
  return new URLSearchParams(body ?? '');
}
