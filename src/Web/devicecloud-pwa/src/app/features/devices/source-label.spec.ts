import { sourceLabel } from './client-path';

const SAF = 'content://com.android.externalstorage.documents';

describe('sourceLabel (issue 0248): a SAF source is never shown as a raw URI', () => {
  it.each([
    ['content://media/external/file', 'Cámara y galería'],
    [`${SAF}/tree/primary%3ADCIM`, 'Almacenamiento interno/DCIM'],
    [`${SAF}/tree/primary%3A`, 'Almacenamiento interno'],
    [`${SAF}/document/primary%3ADocuments%2Finforme.pdf`, 'Almacenamiento interno/Documents/informe.pdf'],
    [`${SAF}/tree/1A2B-3C4D%3AFotos`, '1A2B-3C4D/Fotos'],
    [`${SAF}/tree/primary%3A%E0%A4%A`, 'Carpeta o fichero elegido en el móvil'],
    ['content://otro.proveedor/item/7', 'Carpeta o fichero elegido en el móvil'],
    ['/storage/emulated/0/DCIM', '/storage/emulated/0/DCIM'],
    ['C:\\Users\\lucia', 'C:\\Users\\lucia'],
  ])('%s', (clientPath, label) => expect(sourceLabel(clientPath)).toBe(label));
});
