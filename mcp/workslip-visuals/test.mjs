import assert from "node:assert/strict";
import { createServer } from "node:http";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const packageRoot = path.dirname(fileURLToPath(import.meta.url));

// This suite qualifies the MCP transport/layout only. The native disposable
// SQL/API suite and original SDK contracts own backend authorization evidence.
let moduleEnabled = true;
let metadataUnavailable = false;
const api = createServer((request, response) => {
  const json = (status, body) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(body)); };
  if (request.headers.authorization !== 'Bearer synthetic-mcp-api-scope') return json(401, {});
  if (request.url === '/api/customer-features') return metadataUnavailable
    ? json(503, { error: 'customer_features_unavailable' })
    : json(200, { powerBiReporting: moduleEnabled, revision: 0 });
  if (request.url.startsWith('/api/worksheets/all/report/power-bi/data')) return moduleEnabled
    ? json(200, { employees: [], workHours: [], jobs: [], customers: [] })
    : json(403, { error: 'customer_feature_disabled' });
  return json(200, { activeCount: 1, inReviewCount: 0, approvedCount: 0, rejectedCount: 0, items: [], totalAmount: 0 });
});
await new Promise(resolve => api.listen(0, '127.0.0.1', resolve));
const apiOrigin = `http://127.0.0.1:${api.address().port}`;

const transport = new StdioClientTransport({
  command: "npx",
  args: ["tsx", "src/index.ts"],
  env: {
    ...process.env,
    WORKSLIP_API_URL: apiOrigin,
    WORKSLIP_API_TOKEN: "synthetic-mcp-api-scope",
  },
  cwd: packageRoot,
});

const client = new Client({ name: "test", version: "0.1.0" });
try {
  await client.connect(transport);
  const { tools } = await client.listTools();
  const names = tools.map((tool) => tool.name).sort();
  assert.deepEqual(names, [
    "workslip_create_chart",
    "workslip_create_dashboard",
    "workslip_create_map",
    "workslip_get_economics",
    "workslip_get_engagement",
    "workslip_get_leader_analysis",
  ]);
  const layout = async () => {
    const result = await client.callTool({ name: 'workslip_create_dashboard', arguments: { includeEconomics: false, includeMap: false } });
    assert.ok(!result.isError);
    const text = result.content.find(item => item.type === 'text').text;
    const match = /^Dashboard layout:\n```json\n([\s\S]*?)\n```\n\nRender i Workslip:/.exec(text);
    assert.ok(match, 'Dashboard keeps its documented text/code-fence contract.');
    return JSON.parse(match[1]);
  };
  let result = await layout();
  assert.ok(result.sections.some(item => item.id === 'powerbi'));
  assert.ok(result.sections.some(item => item.id === 'bemanding'));
  moduleEnabled = false;
  result = await layout();
  assert.ok(!result.sections.some(item => ['powerbi', 'bemanding'].includes(item.id)));
  assert.ok(result.sections.some(item => item.id === 'kpi'));
  metadataUnavailable = true;
  result = await layout();
  assert.ok(!result.sections.some(item => ['powerbi', 'bemanding'].includes(item.id)));
  assert.ok(result.sections.some(item => item.id === 'sla'));
} finally {
  await client.close();
  await new Promise(resolve => { api.close(resolve); api.closeAllConnections(); });
}
