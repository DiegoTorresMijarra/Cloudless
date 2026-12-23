import { crumbs } from './crumbs';

describe('crumbs (issue 0154)', () => {
  it('links every ancestor and leaves the folder itself as the current page', () => {
    expect(
      crumbs([
        { id: 'r', name: 'Lucía' },
        { id: 'v', name: 'Viajes' },
        { id: 'y', name: '2024' },
      ]),
    ).toEqual([{ label: 'Lucía', link: ['/files', 'r'] }, { label: 'Viajes', link: ['/files', 'v'] }, { label: '2024' }]);
  });

  it('shows «…» without link for the ancestors that cannot be read', () => {
    expect(crumbs([{ hidden: true }, { id: 'y', name: '2024' }])).toEqual([{ label: '…' }, { label: '2024' }]);
  });
});
