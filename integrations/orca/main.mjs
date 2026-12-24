import net from 'node:net'

const pipe = '\\\\.\\pipe\\CoconutReminder.Orca.v1'
let socket
let subscription

export default function activate(orca) {
  subscription = orca.events.on('agent.status.changed', ({ paneKey, state, receivedAt }) => {
    if (!socket || socket.destroyed) {
      socket = net.createConnection(pipe)
      // The board is optional. If it is closed, try again on the next event.
      socket.on('error', () => {})
    }
    socket.write(JSON.stringify({ paneKey, state, receivedAt }) + '\n')
  })
}

export function deactivate() {
  subscription?.dispose()
  socket?.end()
  socket = undefined
}
