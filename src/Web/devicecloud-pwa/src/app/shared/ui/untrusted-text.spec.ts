import { quoted, untrustedText } from './untrusted-text';

describe('untrustedText', () => {
  it('removes control and format characters, bidirectional ones included', () => {
    expect(untrustedText('Claude\u202Epotksed\u2066\u200F\u0000 Desktop', 60)).toBe(
      'Claudepotksed Desktop',
    );
  });

  it('turns line breaks and runs of spaces into one space', () => {
    expect(untrustedText('  Claude\n\r\t\u2028\u2029  Desktop ', 60)).toBe('Claude Desktop');
  });

  it('truncates by graphemes without splitting one', () => {
    expect(untrustedText('e\u0301'.repeat(10), 4)).toBe('e\u0301'.repeat(4) + '…');
    expect(untrustedText('abcd', 4)).toBe('abcd');
  });

  it('does not let one grapheme carry an unbounded pile of combining marks', () => {
    expect([...untrustedText('a' + '\u0301'.repeat(5000), 60)].length).toBeLessThanOrEqual(241);
  });

  it('keeps markup as plain text', () => {
    expect(untrustedText('<img src=x onerror=alert(1)>', 60)).toBe('<img src=x onerror=alert(1)>');
  });
});

describe('invisible characters and quoting (mid-epic review)', () => {
  it.each([0x061c, 0x00ad, 0xe0000, 0xe0001, 0xe0002, 0xe001f, 0xe0020, 0xe007f])('removes U+%i', (codePoint) => {
    expect(untrustedText(`a${String.fromCodePoint(codePoint)}b`, 60)).toBe('ab');
  });

  it('quotes so that the text cannot close the quotes around it', () => {
    expect(quoted('Fotos» y todo «lo demás')).toBe('«Fotos› y todo ‹lo demás»');
    expect(quoted('a\u00ad\n»')).toBe('«a ›»');
  });
});
