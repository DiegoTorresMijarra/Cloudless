/**
 * Files that try to run in the origin that serves them (issue 0175, storage.md section 12.4). The script leaves a mark in
 * each place the PWA could be read from: a global of the window and of its opener, a cookie, localStorage and a dialog.
 */
const script = `
  for (const target of [window, window.opener, window.parent]) { try { if (target) target.__xss = 'ran'; } catch {} }
  try { document.cookie = 'xss=ran; path=/'; } catch {}
  try { localStorage.setItem('xss', 'ran'); } catch {}
  alert('xss');
`;

const html = `<!doctype html><html><head><title>x</title></head><body><script>${script}</script></body></html>`;

/** A one-page PDF whose OpenAction is a script. It reports what the script can reach from there. */
function pdfWithScript(): Buffer {
  const js = "app.alert('pdf:' + typeof document + ':' + typeof localStorage + ':' + typeof XMLHttpRequest);";
  const objects = [
    '<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>',
    `<< /Type /Action /S /JavaScript /JS (${js.replace(/[()\\]/g, '\\$&')}) >>`,
  ];
  let pdf = '%PDF-1.7\n';
  const offsets = objects.map((body, index) => {
    const offset = pdf.length;
    pdf += `${index + 1} 0 obj\n${body}\nendobj\n`;
    return offset;
  });
  const xref = pdf.length;
  pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
  pdf += offsets.map((offset) => `${String(offset).padStart(10, '0')} 00000 n \n`).join('');
  pdf += `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  return Buffer.from(pdf, 'latin1');
}

export const hostileFiles = {
  html: { name: 'pagina.html', content: Buffer.from(html) },
  svg: {
    name: 'dibujo.svg',
    content: Buffer.from(
      `<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><script><![CDATA[${script}]]></script></svg>`,
    ),
  },
  /** The magic bytes of a JPEG and of a GIF, and a page after them. */
  fakeJpeg: { name: 'foto.jpg', content: Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), Buffer.from(html)]) },
  fakeGif: { name: 'animacion.gif', content: Buffer.from(`GIF89a${html}`) },
  pdf: { name: 'informe.pdf', content: pdfWithScript() },
};

/** What the PDF script says when it runs outside any document: no DOM, no storage, no network. */
export const sandboxedPdfAlert = 'dialog: alert pdf:undefined:undefined:undefined';
