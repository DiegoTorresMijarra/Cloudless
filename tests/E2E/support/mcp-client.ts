import { createHash, randomBytes } from 'node:crypto';
import { expect, type Page } from '@playwright/test';
import { pwaUrl } from './config';
import { accessTokenFor, createActiveUser, superadmin, userPassword, type CreatedUser } from './identity';
import { api, createFolder } from './nodes';
import { login } from './pages';

/**
 * Test client of an AI (issue 0297): a third-party application that the superadmin registers, that obtains its grant on
 * /consent in the browser (Authorization Code with PKCE and `resource`) and that speaks JSON-RPC over HTTP with /mcp.
 * It does not declare MRTR, so what needs the person ends up in her inbox. The C# SDK client is covered by 0295.
 */
const PROTOCOL = '2026-07-28';

/** Loopback address where nothing listens: the code is read from the request the browser makes to it. */
const LOOPBACK = 'http://127.0.0.1:53682/callback';

export interface ToolAnswer {
  readonly status?: string;
  readonly approvalId?: string;
  readonly approvalUrl?: string;
  readonly failureCode?: string;
  readonly [key: string]: unknown;
}

export class McpClient {
  private readonly verifier = randomBytes(32).toString('base64url');
  private accessToken = '';
  private requests = 0;

  private constructor(
    readonly clientId: string,
    readonly redirectUri: string,
  ) {}

  /** The superadmin registers the client; a loopback address is registered without port. */
  static async register(displayName: string, redirectUri = LOOPBACK): Promise<McpClient> {
    const registered = new URL(redirectUri);
    if (registered.hostname === '127.0.0.1') registered.port = '';
    const bearer = await accessTokenFor(superadmin.userName, superadmin.password);
    const response = await api(bearer, 'POST', '/api/admin/oauth-clients', {
      displayName,
      redirectUris: [registered.href],
      allowedScopes: ['dc.mcp', 'offline_access'],
    });
    if (response.status !== 201) throw new Error(`registering the client answered ${response.status}: ${await response.text()}`);
    return new McpClient(((await response.json()) as { clientId: string }).clientId, redirectUri);
  }

  authorizeUrl(): string {
    const query = new URLSearchParams({
      client_id: this.clientId,
      redirect_uri: this.redirectUri,
      response_type: 'code',
      scope: 'dc.mcp offline_access',
      code_challenge: createHash('sha256').update(this.verifier).digest('base64url'),
      code_challenge_method: 'S256',
      state: randomBytes(8).toString('hex'),
      resource: `${pwaUrl}/mcp`,
    });
    return `${pwaUrl}/connect/authorize?${query}`;
  }

  /**
   * The person, already logged in on `page`, grants `actions` over one folder of a Space on /consent (in a tab of her
   * own, which ends on the loopback address) and the client redeems the code.
   */
  async authorize(page: Page, grant: { space: string; folder: string; actions: readonly string[] }): Promise<void> {
    const tab = await page.context().newPage();
    await tab.goto(this.authorizeUrl());
    await tab.getByTestId('scope-add-folder').click();
    const places = tab.getByTestId('picker-name');
    await places.getByText(grant.space, { exact: true }).click();
    await places.getByText(grant.folder, { exact: true }).click();
    await expect(tab.getByTestId('picker-location')).toHaveText(grant.folder);
    await tab.getByTestId('picker-confirm').click();
    await expect(tab.getByTestId('scope-folder')).toHaveCount(1);
    for (const action of grant.actions) await tab.getByRole('checkbox', { name: action, exact: true }).check();
    const redirected = tab.waitForRequest((request) => request.url().startsWith(this.redirectUri));
    await tab.getByTestId('consent-approve').click();
    const code = new URL((await redirected).url()).searchParams.get('code');
    if (!code) throw new Error('the redirection brought no code');
    await tab.close();
    await this.redeem(code);
  }

  private async redeem(code: string): Promise<void> {
    const response = await fetch(`${pwaUrl}/connect/token`, {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({
        grant_type: 'authorization_code',
        client_id: this.clientId,
        code,
        redirect_uri: this.redirectUri,
        code_verifier: this.verifier,
        resource: `${pwaUrl}/mcp`,
      }),
    });
    if (!response.ok) throw new Error(`/connect/token answered ${response.status}: ${await response.text()}`);
    this.accessToken = ((await response.json()) as { access_token: string }).access_token;
  }

  /** One `tools/call` request, with the headers of protocol 2026-07-28 and no capabilities (no MRTR). */
  request(tool: string, args: Record<string, unknown>): Promise<Response> {
    return fetch(`${pwaUrl}/mcp`, {
      method: 'POST',
      headers: {
        accept: 'application/json, text/event-stream',
        authorization: `Bearer ${this.accessToken}`,
        'content-type': 'application/json',
        'mcp-protocol-version': PROTOCOL,
        'mcp-method': 'tools/call',
        'mcp-name': tool,
      },
      body: JSON.stringify({
        jsonrpc: '2.0',
        id: ++this.requests,
        method: 'tools/call',
        params: {
          name: tool,
          arguments: args,
          _meta: {
            'io.modelcontextprotocol/protocolVersion': PROTOCOL,
            'io.modelcontextprotocol/clientCapabilities': {},
          },
        },
      }),
    });
  }

  /** The JSON a tool answers in its first text block; the answer may come as one server-sent event. */
  async call(tool: string, args: Record<string, unknown>): Promise<ToolAnswer> {
    const response = await this.request(tool, args);
    const text = await response.text();
    if (!response.ok) throw new Error(`${tool} answered ${response.status}: ${text}`);
    const json = response.headers.get('content-type')?.startsWith('text/event-stream')
      ? text.split('\n').filter((line) => line.startsWith('data:')).at(-1)!.slice('data:'.length)
      : text;
    const message = JSON.parse(json) as { error?: unknown; result?: { isError?: boolean; content: { text: string }[] } };
    if (!message.result || message.result.isError) throw new Error(`${tool} failed: ${json}`);
    return JSON.parse(message.result.content[0].text) as ToolAnswer;
  }

  /** Calls a tool that only leaves a request for the person and returns the id of that request. */
  async ask(tool: string, args: Record<string, unknown>): Promise<string> {
    const answer = await this.call(tool, args);
    expect(answer.status).toBe('approval_required');
    expect(answer.approvalUrl).toBe(`${pwaUrl}/approvals/${answer.approvalId}`);
    return answer.approvalId!;
  }

  approval(approvalId: string): Promise<ToolAnswer> {
    return this.call('get_approval', { approvalId });
  }
}

export interface Connection {
  readonly user: CreatedUser;
  /** Bearer of the person for the API, to prepare and check data. */
  readonly bearer: string;
  readonly space: { id: string; name: string; rootNodeId: string };
  readonly folderId: string;
  readonly client: McpClient;
}

/**
 * A new person, logged in on `page`, with a folder of her personal Space, and a client she has authorized over it with
 * the actions of those labels.
 */
export async function connectAi(page: Page, prefix: string, actions: readonly string[], folder = 'Fotos'): Promise<Connection> {
  const user = await createActiveUser('user', prefix);
  const bearer = await accessTokenFor(user.userName, userPassword);
  const spaces = (await (await api(bearer, 'GET', '/api/spaces')).json()) as (Connection['space'] & { kind: string })[];
  const space = spaces.find((s) => s.kind === 'personal')!;
  const folderId = await createFolder(bearer, space.rootNodeId, folder);
  const client = await McpClient.register(`Asistente ${user.userName}`);
  await login(page, user.userName, userPassword);
  await client.authorize(page, { space: space.name, folder, actions });
  return { user, bearer, space, folderId, client };
}
