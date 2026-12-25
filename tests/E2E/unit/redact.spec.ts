import { expect, test } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { resolve } from 'node:path';

/** What `run.sh` passes every artifact of a failed run through; the repository and its artifacts are public. */
const redact = (line: string) =>
  execFileSync('bash', ['-c', 'source "$1"; redact', 'bash', resolve(__dirname, '../android/redact.sh')], { input: line, encoding: 'utf8' });

const secrets = [
  'password=s3cr3t&x=1',
  '{"refresh_token":"s3cr3t"}',
  'Installation code: s3cr3t',
  'Authorization: Bearer s3cr3t',
  'https://localhost/invitation#s3cr3t',
  String.raw`{"body":"{\"password\":\"s3cr3t\"}"}`,
  String.raw`{"body":"{\u0022link_code\u0022:\u0022s3cr3t\u0022}"}`,
  String.raw`{"token": "s3\u002Bcr3t"}`,
  '/connect/authorize?returnUrl=%2Fcallback%3Fcode%3Ds3cr3t%26state%3D1',
  'redirect_uri=x%26code_verifier%3Ds3cr3t',
  'password=ab%40s3cr3t',
  '{%22access_token%22%3A%22s3cr3t%22}',
  'https%3A%2F%2Flocalhost%2Finvitation%23s3cr3t',
  'Authorization%3A%20Bearer%20s3cr3t',
];

for (const line of secrets) {
  test(`hides the secret of ${line.replace('s3cr3t', '…')}`, () => {
    const out = redact(line);
    expect(out).not.toContain('s3cr3t');
    expect(out).not.toContain('cr3t');
    expect(out).toContain('***');
  });
}

test('keeps what is not a secret', () => {
  const line = 'GET /api/devices?state=Completed&error_code=quota_exceeded 200';

  expect(redact(line).trim()).toBe(line);
  expect(redact('code%3Dabc%26state%3D1').trim()).toBe('code%3D***%26state%3D1');
});
