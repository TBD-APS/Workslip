// Synthetic loopback Authy for the "Log ind med Authy" browser journey.
// Development runners only: discovery, JWKS, /authorize, /token (PKCE S256),
// /introspect. Tokens carry the real Authy issuer and are signed with a key
// that exists only for this run. No account, provider or network call.
import { createServer } from 'node:http';
import { createHash, generateKeyPairSync, randomBytes, sign } from 'node:crypto';
import { rename, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

export const client = 'a5400000-0000-4000-8000-000000000021';
export const authyOrganization = 'a5400000-0000-4000-8000-000000000022';
export const person = 'a5400000-0000-4000-8000-000000000023';
const issuer = 'https://authy.mrsoftware.dk';
const roles = new Set(['admin', 'employee', 'dispatcher', 'agent']);
const guid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;

export async function startAuthyLogin(nativeOrganization, redirectUri) {
  if (!guid.test(nativeOrganization)) throw Error('Explicit synthetic native organization required.');
  const redirect = new URL(redirectUri);
  if (redirect.protocol !== 'http:' || !['127.0.0.1', 'localhost'].includes(redirect.hostname)) throw Error('Loopback redirect required.');

  const key = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const kid = randomBytes(8).toString('hex');
  const jwk = { ...key.publicKey.export({ format: 'jwk' }), kid, use: 'sig', alg: 'RS256' };
  const codes = new Map(), tokens = new Set();
  const fixture = { role: 'employee', active: true, authorizations: 0, exchanges: 0, introspections: 0, failures: 0 };
  let origin = '';

  const json = (response, status, value) => {
    response.writeHead(status, { 'content-type': 'application/json', 'cache-control': 'no-store' });
    response.end(JSON.stringify(value));
  };
  const body = async request => {
    let value = '';
    for await (const chunk of request) { value += String(chunk); if (value.length > 16384) throw Error('Synthetic request too large.'); }
    return value;
  };
  const encode = value => Buffer.from(JSON.stringify(value)).toString('base64url');
  const issue = () => {
    const now = Math.floor(Date.now() / 1000);
    const input = encode({ alg: 'RS256', typ: 'JWT', kid }) + '.' + encode({
      iss: issuer, aud: client, sub: person, iat: now, exp: now + 300,
      authy_superadmin: false, authy_access_version: 1, authy_security_epoch: 'synthetic-epoch',
      authy_roles: [{ org: authyOrganization, role: fixture.role }],
    });
    const token = input + '.' + sign('RSA-SHA256', Buffer.from(input), key.privateKey).toString('base64url');
    tokens.add(token);
    return token;
  };
  const state = () => ({ role: fixture.role, active: fixture.active, authorizations: fixture.authorizations,
    exchanges: fixture.exchanges, introspections: fixture.introspections, failures: fixture.failures });

  const server = createServer(async (request, response) => {
    try {
      const url = new URL(request.url ?? '/', origin);
      if (url.pathname === '/__state' && request.method === 'GET') return json(response, 200, state());
      if (url.pathname === '/__state' && request.method === 'POST') {
        const input = JSON.parse(await body(request));
        const valid = input && !Array.isArray(input) && Object.entries(input).every(([name, value]) =>
          (name === 'role' && roles.has(value)) || (name === 'active' && typeof value === 'boolean'));
        if (!valid) return json(response, 400, { error: 'invalid_synthetic_state' });
        Object.assign(fixture, input);
        return json(response, 200, state());
      }
      if (url.pathname === '/.well-known/openid-configuration' && request.method === 'GET') {
        return json(response, 200, { issuer, authorization_endpoint: `${origin}/authorize`, token_endpoint: `${origin}/token`,
          introspection_endpoint: `${origin}/introspect`, jwks_uri: `${origin}/jwks`, response_types_supported: ['code'],
          code_challenge_methods_supported: ['S256'], subject_types_supported: ['public'], id_token_signing_alg_values_supported: ['RS256'] });
      }
      if (url.pathname === '/jwks' && request.method === 'GET') return json(response, 200, { keys: [jwk] });
      if (url.pathname === '/authorize' && request.method === 'GET') {
        fixture.authorizations++;
        const query = url.searchParams;
        const challenge = query.get('code_challenge') ?? '';
        if (query.get('response_type') !== 'code' || query.get('client_id') !== client || query.get('redirect_uri') !== redirect.href
          || query.get('code_challenge_method') !== 'S256' || !/^[A-Za-z0-9_-]{43}$/.test(challenge) || !query.get('state')) {
          throw Error('Invalid synthetic authorization request.');
        }
        // The person is already signed in to Authy: answer straight away, as Authy does.
        const code = randomBytes(24).toString('base64url');
        codes.set(code, { challenge, expires: Date.now() + 60_000 });
        const target = new URL(redirect.href);
        target.searchParams.set('code', code);
        target.searchParams.set('state', query.get('state'));
        response.writeHead(302, { location: target.href, 'cache-control': 'no-store' });
        return response.end();
      }
      if (url.pathname === '/token' && request.method === 'POST') {
        fixture.exchanges++;
        const form = new URLSearchParams(await body(request));
        const grant = codes.get(form.get('code') ?? '');
        codes.delete(form.get('code') ?? '');
        const verifier = form.get('code_verifier') ?? '';
        if (form.get('grant_type') !== 'authorization_code' || form.get('client_id') !== client || form.has('client_secret')
          || form.get('redirect_uri') !== redirect.href || !grant || grant.expires < Date.now()
          || createHash('sha256').update(verifier).digest('base64url') !== grant.challenge) {
          return json(response, 400, { error: 'invalid_grant' });
        }
        return json(response, 200, { token_type: 'Bearer', expires_in: 300, access_token: issue() });
      }
      if (url.pathname === '/introspect' && request.method === 'POST') {
        fixture.introspections++;
        const form = new URLSearchParams(await body(request));
        if (form.get('client_id') !== client) throw Error('Unexpected introspection client.');
        return json(response, 200, { active: fixture.active && tokens.has(form.get('token') ?? '') });
      }
      throw Error('Unexpected synthetic Authy request.');
    } catch {
      fixture.failures++;
      if (!response.headersSent) json(response, 500, { error: 'synthetic_protocol_failure' }); else response.end();
    }
  });

  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  origin = `http://127.0.0.1:${server.address().port}`;
  fixture.environment = {
    WORKSLIP_AUTHY_LOGIN_UX: `${origin}/`,
    WORKSLIP_AUTHY_LOGIN_SUBJECT: person,
    AuthyLogin__ClientId: client,
    AuthyLogin__RedirectUri: redirect.href,
    AuthyLogin__Authority: origin,
    AuthyLogin__Organizations__0__AuthyOrganizationId: authyOrganization,
    AuthyLogin__Organizations__0__WorkslipOrganizationId: nativeOrganization,
  };
  fixture.close = () => new Promise(resolve => { server.close(resolve); server.closeAllConnections(); });
  return fixture;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [nativeOrganization, redirectUri, environmentFile] = process.argv.slice(2);
  if (!environmentFile || !path.isAbsolute(environmentFile)) throw Error('Use a private run-owned environment file.');
  const fixture = await startAuthyLogin(nativeOrganization, redirectUri);
  const quote = value => "'" + value.replaceAll("'", "'\\''") + "'";
  await writeFile(environmentFile + '.pending', Object.entries(fixture.environment).map(([k, v]) => `export ${k}=${quote(v)}`).join('\n') + '\n', { mode: 0o600 });
  await rename(environmentFile + '.pending', environmentFile);
  for (const signal of ['SIGTERM', 'SIGINT']) process.once(signal, async () => { await fixture.close(); process.exit(0); });
}
