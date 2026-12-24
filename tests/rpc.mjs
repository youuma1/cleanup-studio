import assert from 'node:assert/strict'

// Exercise the actual browser client with an in-memory WebView transport.
const sent = []
const host = Object.assign(new EventTarget(), {postMessage: request => sent.push(request)})
globalThis.window = Object.assign(new EventTarget(), {chrome: {webview: host}})
const {call} = await import('../ui/rpc.ts')
const respond = message => host.dispatchEvent(new MessageEvent('message', {data: {jsonrpc:'2.0', ...message}}))
const scan = call('disk.analyze')
const changes = call('disk.changes')
const invalid = call('disk.getLargest', {offset:-1})
const rejected = assert.rejects(invalid, code => code === -32602)
respond({id:sent[2].id, error:{code:-32602}})
respond({id:null, error:{code:-32600}})
await rejected
const cancel = call('cancel')
assert.equal(sent[3].params.operationId, sent[0].id)
respond({id:sent[3].id, result:true})
await cancel
const cancelled = assert.rejects(scan, code => code === -32800)
respond({id:sent[0].id, error:{code:-32800}})
respond({id:sent[1].id, result:'still active'})
await cancelled
assert.equal(await changes, 'still active')
const pending = assert.rejects(call('disk.changes'), code => code === -32000)
window.dispatchEvent(new Event('pagehide'))
await pending
console.log('PASS concurrent RPC isolation, targeted cancellation and page teardown')
