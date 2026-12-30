// Plays a map on this PC only: starts the server, opens the player, stops the server afterwards.
// Used by the play button in Workshop and by "Test Game.bat".
const { spawn } = require('child_process')
const fs = require('fs')
const net = require('net')
const path = require('path')

const client = path.join(__dirname, '..')
const hostServer = path.join(client, 'HostServer')
const player = path.join(client, 'Player.exe')
const source = process.argv[2] ? path.resolve(process.argv[2]) : path.join(__dirname, 'test.brk')

// Something may already be hosting on this port, either on every address or only on this PC
const answers = (port) => new Promise((done) => {
    const socket = net.connect(port, '127.0.0.1')
    const finish = (result) => { socket.destroy(); done(result) }
    socket.setTimeout(400, () => finish(false))
    socket.once('connect', () => finish(true))
    socket.once('error', () => finish(false))
})
const canListen = (port) => new Promise((done) => {
    const probe = net.createServer()
    probe.once('error', () => done(false))
    probe.listen(port, '127.0.0.1', () => probe.close(() => done(true)))
})

async function freePort() {
    for (let port = 42480; port < 42500; port++) {
        if (await canListen(port) && !(await answers(port))) return port
    }
    throw new Error('No free port was found. Close some other test games and try again.')
}

async function main() {
    for (const file of [player, path.join(hostServer, 'host.js'), source]) {
        if (!fs.existsSync(file)) throw new Error('This file is missing: ' + file)
    }
    const port = await freePort()
    const map = `workshop_test_${port}.brk`
    const copy = path.join(hostServer, 'maps', map)
    fs.copyFileSync(source, copy)

    // A test game must never show up as one of your public servers
    const env = { ...process.env }
    delete env.BRIKSY_SERVER
    delete env.BRIKSY_KEY

    const server = spawn(process.execPath, ['-r', path.join(__dirname, 'this_pc_only.js'), 'host.js', map, String(port)],
        { cwd: hostServer, env, stdio: ['ignore', 'pipe', 'inherit'] })
    const cleanUp = () => {
        server.kill()
        fs.rmSync(copy, { force: true })
    }
    process.on('exit', cleanUp)

    await new Promise((ready, fail) => {
        const timer = setTimeout(() => fail(new Error('The server took too long to start.')), 30000)
        let log = ''
        server.stdout.on('data', (data) => {
            process.stdout.write(data)
            if (log === null) return
            log += data
            if (log.includes('Listening on port')) { log = null; clearTimeout(timer); ready() }
        })
        server.once('error', fail)
        server.once('exit', () => { clearTimeout(timer); fail(new Error('The server stopped.')) })
    })

    console.log('\nStarting the game. This window closes when you quit it.\n')
    await new Promise((done, fail) => {
        const game = spawn(player, [`local/local/${port}`], { cwd: client, stdio: 'ignore' })
        game.once('error', fail)
        game.once('exit', done)
        server.once('exit', () => fail(new Error('The server stopped while you were playing.')))
    })
}

main().then(() => process.exit(0), (err) => {
    console.error('\nThe test game could not run: ' + err.message)
    process.exit(1)
})
