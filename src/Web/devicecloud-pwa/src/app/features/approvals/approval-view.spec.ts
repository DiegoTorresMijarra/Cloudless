import { parseView } from './approval-view';

// The shapes of `view` that the server operations send today (Storage, Backup, Identity and Authorization).
const warnings = ['No se puede deshacer'];
const details = [{ label: 'Espacio', value: 'Casa' }];
const target = { role: 'target', kind: 'folder', name: 'Fotos', path: '/Casa/Fotos' };
const gone = { targets: [], details: [], warnings: ['Ya no está disponible.'] };
const user = { type: 'user', name: 'ana', displayName: null, exists: true };

const shapes: [string, Record<string, unknown>][] = [
  ['trash, delete a Version or purge', { targets: [{ ...target, fileCount: 12, sizeBytes: 2048 }], details, warnings }],
  [
    'write a file',
    {
      targets: [{ ...target, kind: 'file' }],
      content: { size: 4, sha256: 'ab12', preview: null, previewTruncated: false },
      details,
      warnings: [],
    },
  ],
  ['restore a Version', { targets: [{ ...target, kind: 'file', sizeBytes: 4 }], details, warnings: [] }],
  [
    'move a Node',
    {
      targets: [
        { ...target, role: 'source', fileCount: 3, sizeBytes: 9 },
        { ...target, role: 'destination' },
      ],
      details,
      newReaders: [{ userName: 'ana', displayName: 'Ana' }],
      warnings,
    },
  ],
  ['a backup Job', { targets: [{ ...target, role: 'destination' }], details, warnings }],
  ['issue a Token', { targets: [target], details: [{ label: 'Tipo', value: 'Personal' }], warnings: [] }],
  ['manage a User', { targets: [], principal: user, details, warnings }],
  [
    'change a permission',
    { targets: [target], principal: { ...user, type: 'group', displayName: 'Familia' }, details: [...details, { label: 'Miembros', value: 'ana, luis' }], warnings },
  ],
  ['something that is gone', gone],
];

describe('parseView with the views of the server', () => {
  it.each(shapes)('explains everything of «%s»', (_, view) => {
    const parsed = parseView(view);

    expect(parsed.rest).toBeNull();
    expect(parsed.targets).toEqual(view['targets']);
    expect(parsed.details).toEqual(view['details']);
    expect(parsed.warnings).toEqual(view['warnings']);
  });
});
