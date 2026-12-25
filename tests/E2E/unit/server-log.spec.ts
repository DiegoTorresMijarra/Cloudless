import { expect, test } from '@playwright/test';
import { answersIn, requestsIn } from '../android/server-log';

const log = [
  'info: Microsoft.AspNetCore.Hosting.Diagnostics[1]',
  '      Request starting HTTP/1.1 POST https://localhost:8443/connect/token - application/x-www-form-urlencoded 60',
  '      Request finished HTTP/1.1 POST https://localhost:8443/connect/token - 400 - application/json;+charset=utf-8 51.8825ms',
  '      Request starting HTTP/2 GET https://localhost:8443/api/backup/jobs?deviceId=1 - - -',
  '      Request finished HTTP/2 GET https://localhost:8443/api/backup/jobs?deviceId=1 - 200 12 application/json 3.1ms',
  '      Request finished HTTP/1.1 GET http://localhost:8080/health/ready - 200 - text/plain 1.0ms',
].join('\n');

test('reads what was asked over TLS', () => {
  expect(requestsIn(log)).toEqual(['POST /connect/token', 'GET /api/backup/jobs']);
});

test('reads what each request was answered', () => {
  expect(answersIn(log)).toEqual(['POST /connect/token 400', 'GET /api/backup/jobs 200']);
});
