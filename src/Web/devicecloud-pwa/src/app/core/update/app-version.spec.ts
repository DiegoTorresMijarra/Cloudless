import { versionMismatch } from './app-version';

describe('app version against the server (issue 0244)', () => {
  it.each([
    ['1.2.0', '1.3.0', 'app_outdated'],
    ['1.9.9', '1.10.0', 'app_outdated'],
    ['1.3.0', '1.2.5', 'server_outdated'],
    ['1.2.0', '1.2.0', null],
    ['1.2.0+7', '1.2.0', null],
    ['1.5.0-rc.1', '1.5.0', 'app_outdated'],
    ['1.5.0', '1.5.0-rc.1', 'server_outdated'],
    ['1.5.0-rc.1+7', '1.5.0-rc.1', null],
    ['1.2.0', null, null],
    [null, '1.2.0', null],
    ['dev', '1.2.0', null],
  ])('app %s, server %s', (app, server, expected) => {
    expect(versionMismatch(app, server)).toBe(expected);
  });
});
