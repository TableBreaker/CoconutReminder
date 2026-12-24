import assert from 'node:assert/strict'
import { EventEmitter } from 'node:events'
import net from 'node:net'
import test from 'node:test'
import { mountWorker } from 'orca/testing'
import * as plugin from './main.mjs'

test('sends only pane, state and time, reusing the connection and recovering after disconnect', async t => {
  const sockets = []
  const lines = []
  t.mock.method(net, 'createConnection', path => {
    assert.equal(path, '\\\\.\\pipe\\CoconutReminder.Orca.v1')
    const socket = new EventEmitter()
    socket.write = data => lines.push(data)
    socket.end = () => { socket.destroyed = true }
    sockets.push(socket)
    return socket
  })
  const worker = await mountWorker(plugin)
  const send = (state, receivedAt) => worker.emit('agent.status.changed', {
    paneKey: 'chat-a', workspaceId: 'workspace', title: 'private title',
    sessionId: 'provider-session', state, receivedAt
  })

  await send('working', 1)
  await send('waiting', 2)
  assert.equal(sockets.length, 1)
  sockets[0].end()
  sockets[0].emit('error', new Error('board offline'))
  await send('done', 3)
  assert.equal(sockets.length, 2)
  assert.deepEqual(lines, ['working', 'waiting', 'done'].map((state, i) =>
    JSON.stringify({ paneKey: 'chat-a', state, receivedAt: i + 1 }) + '\n'))
  await worker.deactivate()
  assert.equal(sockets[1].destroyed, true)
  assert.deepEqual(worker.refusals, [])
})
