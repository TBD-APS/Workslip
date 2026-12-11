// Isolated signed protocol for the existing Development SQL/API/browser runners.
// The app still executes the original Boney SDKs. No account/provider call.
import { createServer } from 'node:http';
import { generateKeyPairSync, sign, verify } from 'node:crypto';
import { mkdtemp, writeFile, rename, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

export const client = 'a5400000-0000-4000-8000-000000000001';
export const customer = 'a5400000-0000-4000-8000-000000000004';
const machine = 'mc_workslip_synthetic_metadata';
const audience = 'a5400000-0000-4000-8000-000000000002';
const connection = 'a5400000-0000-4000-8000-000000000003';
const issuer = 'https://authy.mrsoftware.dk';

export async function startCustomerMetadata(nativeOrganization) {
  if (!/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/.test(nativeOrganization)) throw Error('Explicit synthetic native organization required.');
  const key = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  const jwtKey = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const directory = await mkdtemp(path.join(tmpdir(), 'workslip-customer-ux-'));
  const file = path.join(directory, 'synthetic-private.pem');
  await writeFile(file, key.privateKey.export({ format: 'pem', type: 'pkcs8' }), { mode: 0o600 });
  const nonces = new Set(), tokens = new Set();
  const fixture = { environment: {}, enabled: true, unavailable: false, foreignScope: false, exchanges: 0, reads: 0, failures: 0 };
  const json = (response, status, value) => { response.writeHead(status, { 'content-type': 'application/json', 'cache-control': 'no-store' }); response.end(JSON.stringify(value)); };
  const encode = value => Buffer.from(JSON.stringify(value)).toString('base64url');
  const issue = () => {
    const now = Math.floor(Date.now() / 1000);
    const input = encode({ alg: 'RS256', typ: 'JWT' }) + '.' + encode({ iss: issuer, sub: machine, aud: audience,
      authy_kind: 'machine', authy_connection: connection, authy_machine_version: 1, authy_security_epoch: 'a'.repeat(43), iat: now, exp: now + 120 });
    const token = input + '.' + sign('RSA-SHA256', Buffer.from(input), jwtKey.privateKey).toString('base64url');
    tokens.add(token); return token;
  };
  const body = async request => {
    let value = ''; for await (const chunk of request) { value += String(chunk); if (value.length > 16384) throw Error('Synthetic request too large.'); }
    return value;
  };
  const state = () => ({ enabled: fixture.enabled, unavailable: fixture.unavailable, foreignScope: fixture.foreignScope,
    exchanges: fixture.exchanges, reads: fixture.reads, failures: fixture.failures });
  const server = createServer(async (request, response) => {
    try {
      if (request.url === '/__state' && request.method === 'GET') return json(response, 200, state());
      if (request.url === '/__state' && request.method === 'POST') {
        const input = JSON.parse(await body(request));
        if (!input || Array.isArray(input) || Object.entries(input).some(([k, v]) => !['enabled', 'unavailable', 'foreignScope'].includes(k) || typeof v !== 'boolean'))
          return json(response, 400, { error: 'invalid_synthetic_state' });
        Object.assign(fixture, input); return json(response, 200, state());
      }
      if (request.method === 'POST' && request.url === '/token') {
        fixture.exchanges++;
        const form = new URLSearchParams(await body(request));
        const parts = (form.get('client_assertion') ?? '').split('.');
        if (form.get('grant_type') !== 'client_credentials' || parts.length !== 3) throw Error('Invalid synthetic assertion.');
        const claims = JSON.parse(Buffer.from(parts[1], 'base64url').toString('utf8'));
        if (claims.iss !== machine || claims.sub !== machine || claims.aud !== issuer + '/token' || claims.exp - claims.iat !== 90 ||
          typeof claims.jti !== 'string' || nonces.has(claims.jti) || !verify('sha256', Buffer.from(parts[0] + '.' + parts[1]),
            { key: key.publicKey, dsaEncoding: 'ieee-p1363' }, Buffer.from(parts[2], 'base64url'))) throw Error('Invalid synthetic P256 assertion.');
        nonces.add(claims.jti); return json(response, 200, { token_type: 'Bearer', expires_in: 120, access_token: issue() });
      }
      if (request.method !== 'GET' || request.url !== `/api/v1/apps/${client}/organizations/${customer}/features` ||
          !tokens.has((request.headers.authorization ?? '').replace(/^Bearer /, ''))) throw Error('Unexpected customer scope or credential.');
      fixture.reads++;
      if (fixture.unavailable) return json(response, 503, { error: 'synthetic-private-provider-detail' });
      return json(response, 200, { schemaVersion: 1, scope: { applicationId: client, tenantId: fixture.foreignScope ? client : customer }, version: 0,
        features: [{ key: 'power-bi-reporting', name: 'Power BI-rapportering', description: 'Virksomhedsstatistik og den planlagte Power BI-eksport.',
          group: 'Rapporter', configuredEnabled: fixture.enabled, enabled: fixture.enabled, reason: null, dependencies: [], customImplementation: false }] });
    } catch {
      fixture.failures++; if (!response.headersSent) json(response, 500, { error: 'synthetic_protocol_failure' }); else response.end();
    }
  });
  try {
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const port = server.address().port;
    fixture.environment = { WORKSLIP_CUSTOMER_METADATA_UX: `http://127.0.0.1:${port}/`, CustomerFeatures__ClientId: client,
      CustomerFeatures__Organizations__0__Organization: nativeOrganization, CustomerFeatures__Organizations__0__AuthyOrganization: customer,
      CustomerFeatures__Organizations__0__MachineClientId: machine, CustomerFeatures__Organizations__0__Audience: audience,
      CustomerFeatures__Organizations__0__ConnectionId: connection, CustomerFeatures__Organizations__0__PrivateKeyFile: file };
    fixture.close = async () => { await new Promise(resolve => { server.close(resolve); server.closeAllConnections(); }); await rm(directory, { recursive: true, force: true }); };
    return fixture;
  } catch (error) { server.close(); await rm(directory, { recursive: true, force: true }); throw error; }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [nativeOrganization, environmentFile] = process.argv.slice(2);
  if (!environmentFile || !path.isAbsolute(environmentFile)) throw Error('Use a private run-owned environment file.');
  const fixture = await startCustomerMetadata(nativeOrganization);
  const quote = value => "'" + value.replaceAll("'", "'\\''") + "'";
  await writeFile(environmentFile + '.json.pending', JSON.stringify(fixture.environment), { mode: 0o600 });
  await rename(environmentFile + '.json.pending', environmentFile + '.json');
  await writeFile(environmentFile + '.pending', Object.entries(fixture.environment).map(([k, v]) => `export ${k}=${quote(v)}`).join('\n') + '\n', { mode: 0o600 });
  await rename(environmentFile + '.pending', environmentFile);
  for (const signal of ['SIGTERM', 'SIGINT']) process.once(signal, async () => { await fixture.close(); process.exit(0); });
}
