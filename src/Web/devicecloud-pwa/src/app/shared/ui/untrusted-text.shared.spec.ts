// The same cases as the DisplayText of the server (mcp.md 5.5).
import cases from '../../../../../../../tests/Unit/Approvals/display-text-cases.json';
import { untrustedText } from './untrusted-text';

describe('untrustedText and the DisplayText of the server', () => {
  it.each(cases)('$name', ({ input, max, expected }) => {
    expect(untrustedText(input, max)).toBe(expected);
  });
});
