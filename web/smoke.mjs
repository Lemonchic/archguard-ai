// Run against a disposable instance. Creates a workspace project and a developer account.
import assert from 'node:assert/strict';
import { setTimeout as delay } from 'node:timers/promises';
import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr';

const base = process.env.ARCHGUARD_URL || 'http://127.0.0.1:8080';
const password = process.env.ADMIN_PASSWORD;
assert(password, 'Set ADMIN_PASSWORD');
let token = '';
async function request(path, body, method = body ? 'POST' : 'GET', status = 200) {
  const headers = token ? { Authorization: 'Bearer ' + token } : {};
  if (body && !(body instanceof FormData)) headers['Content-Type'] = 'application/json';
  const r = await fetch(base + path, { method, headers, body: body instanceof FormData ? body : JSON.stringify(body) });
  assert.equal(r.status, status, method + ' ' + path + ' returned ' + r.status);
  if (!r.ok) return;
  return r.headers.get('content-type')?.includes('json') ? r.json() : r;
}

assert.equal((await request('/health')).status, 'ok');
assert.match(await (await request('/')).text(), /<ag-app>/);
const demo = await request('/api/demo');
assert.equal(demo.length, 7);
assert.equal(demo.at(-1).report.model.partial, false);
assert.deepEqual(demo.at(-1).report.components, [['Orders', 'Payments']]);
const preview = await request('/api/demo/7/scan', {rules:{Cycle:'Critical'},syncPairs:[]});
assert.deepEqual(preview.findings.map(f=>f.rule), ['Cycle']);
await request('/api/projects', undefined, 'GET', 401);
token = (await request('/api/login', {name:process.env.ADMIN_NAME || 'admin', password})).token;
const id = crypto.randomUUID();
const project = await request('/api/projects',{name:'Smoke '+id},'POST',201);
const path = '/api/projects/' + project.id;
const other = await request('/api/projects',{name:'Other '+id},'POST',201);
await request(path+'/policy',{rules:{},syncPairs:[]},'PUT',400);
await request(path+'/policy',demo.at(-1).report.policy,'PUT');
const form = new FormData();
form.append('repository','https://example.com/owner/repo');
await request('/api/inspect',form,'POST',400);
const broken = new FormData();
broken.append('file', new Blob(['not a ZIP']), 'bad.zip');
await request('/api/inspect',broken,'POST',400);
const zip = async version => {
  const data = new FormData();
  data.append('file', await (await request('/api/demo/'+version+'.zip')).blob(), 'shop.zip');
  return data;
};
const first = await zip(6);
assert.equal((await request('/api/inspect',first)).roots.length,7);
const hub = new HubConnectionBuilder().withUrl(base+'/hub/progress',{
  accessTokenFactory:()=>token, transport:HttpTransportType.LongPolling
}).configureLogging(LogLevel.Error).build();
const events = [];
hub.on('Progress', e => { events.push(e); });

async function scan(data) {
  const job = await request(path+'/scans',data,'POST',202);
  for (let n=0; n<150; n++) {
    const row = await request('/api/scans/'+job.id);
    assert.notEqual(row.state, 'Failed', row.error);
    if (row.state === 'Completed') return row.id;
    await delay(100);
  }
  assert.fail('Scan timed out');
}

await hub.start();
try {
  const a = await scan(first);
  const next = await zip(7);
  next.append('baselineId', a);
  await request('/api/projects/'+other.id+'/scans',next,'POST',400);
  const b = await scan(next);
  const report = await request('/api/scans/'+b+'/report?download=true');
  assert.equal(report.findings.length, demo.at(-1).report.findings.length);
  assert(report.findings.some(f=>f.rule==='Contract'));
  assert.equal(report.metrics.length,7);
  const diff = await request('/api/scans/'+b+'/compare/'+a);
  assert.equal(diff.added.length,1);
  assert.equal(diff.removed.length,1);
  for(let n=0; n<30 && !events.some(e=>e.id===b && e.progress===100);n++) await delay(100);
  assert.deepEqual(events.filter(e=>e.id===b).map(e=>e.progress), [10,35,55,72,92,100]);
} finally { await hub.stop(); }

const dev = {name:'dev-'+id, password:crypto.randomUUID()};
const lead = {name:'architect-'+id, password:crypto.randomUUID()};
await request('/api/accounts',{...lead,role:'Architect'});
assert.equal((await request('/api/accounts',dev)).role,'Developer');
token = (await request('/api/login',lead)).token;
await request('/api/projects',{name:'Lead '+id},'POST',201);
await request(path+'/policy',project.policy,'PUT');
await request('/api/accounts',undefined,'GET',403);
await request('/api/accounts',{...lead,role:'Admin'},'POST',403);
token = (await request('/api/login',dev)).token;
await request('/api/accounts',undefined,'GET',403);
await request(path+'/policy',project.policy,'PUT',403);
await request('/api/projects',{name:'Forbidden'},'POST',403);
assert.equal((await request(path+'/scans')).length,2);
console.log('OK: UI, health, demo, JWT, roles, project isolation, ZIP, queue, SignalR, history, reports and comparison.');
