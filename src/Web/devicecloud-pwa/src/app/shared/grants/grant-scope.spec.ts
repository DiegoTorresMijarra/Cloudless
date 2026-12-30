import { scopeOfGrant } from './grant-scope';
import { TOKEN_ACTIONS } from '../api/token-api';
import { GRANT_ACTION_GROUPS } from './grant-scope';

describe('action groups of a grant (issue 0293)', () => {
  const actions = () => GRANT_ACTION_GROUPS.flatMap((group) => group.actions);

  it('has the labels of pwa.md §16.3', () => {
    expect(GRANT_ACTION_GROUPS.map((group) => group.label)).toEqual([
      'Ver y descargar',
      'Ver Versiones anteriores',
      'Crear y modificar',
      'Mover y renombrar',
      'Enviar a la papelera y borrar definitivamente',
      'Restaurar',
      'Gestionar copias de seguridad',
    ]);
  });

  it('offers every action a client may get once, and never share, admin nor token.issue', () => {
    expect([...actions()].sort()).toEqual([...TOKEN_ACTIONS].sort());
    for (const forbidden of ['share', 'admin', 'token.issue']) expect(actions()).not.toContain(forbidden);
  });
});

describe('scopeOfGrant with a Node that is gone (issue 0294)', () => {
  it('marks a `missing` Node as gone, without name nor path', () => {
    const scope = scopeOfGrant({ scopeNodeIds: ['n-x'], scopeActions: ['read'], requireOutOfBandApproval: false, nodes: [{ id: 'n-x', missing: true }] });

    expect(scope.folders).toEqual([{ id: 'n-x', path: null, problem: 'gone' }]);
  });
});
