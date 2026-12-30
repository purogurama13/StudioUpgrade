// Loaded before host.js in test games, so the server's own files stay unchanged.
const fs = require('fs')
const net = require('net')
const path = require('path')

// Only this PC can join
const listen = net.Server.prototype.listen
net.Server.prototype.listen = function (port, address, ...rest) {
    return listen.call(this, port, address === '0.0.0.0' ? '127.0.0.1' : address, ...rest)
}

// Leave the public listing of a dedicated server alone
const readFileSync = fs.readFileSync
fs.readFileSync = function (file, ...rest) {
    if (typeof file === 'string' && path.basename(file) === 'dedicated.key') {
        throw Object.assign(new Error('not used in test games'), { code: 'ENOENT' })
    }
    return readFileSync.call(this, file, ...rest)
}
