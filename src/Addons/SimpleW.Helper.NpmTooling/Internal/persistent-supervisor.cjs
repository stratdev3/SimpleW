// Internal embedded persistent supervisor. No public control command or third-party dependencies.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const net = require('node:net');
const crypto = require('node:crypto');
const { spawn } = require('node:child_process');

const protocol = 1;
const maxFrame = 256 * 1024;
const hash = text => crypto.createHash('sha256').update(text, 'utf8').digest('hex');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

// Must agree with PersistentNpmStore when validating private session metadata.
function locations(source) {
    source = path.resolve(source);
    const windows = process.platform === 'win32';
    const identity = hash(windows ? source.toUpperCase() : source);
    const data = windows ? process.env.LOCALAPPDATA :
        (process.env.XDG_DATA_HOME && path.isAbsolute(process.env.XDG_DATA_HOME)
            ? process.env.XDG_DATA_HOME : path.join(os.homedir(), '.local', 'share'));
    if (!data) throw new Error('Cannot locate the per-user npm runtime directory.');
    const root = path.resolve(data, 'SimpleW', 'NpmTooling');
    const userKey = hash(windows ? root.toUpperCase() : root).slice(0, 16);
    return {
        source,
        stateFile: path.join(root, identity, 'session.json'),
        endpoint: windows ? `\\\\.\\pipe\\simplew-npm-${userKey}-${identity}` :
            `/tmp/simplew-npm-${userKey}/${identity.slice(0, 32)}.sock`
    };
}

function readState(file) {
    if (fs.lstatSync(file).isSymbolicLink()) throw new Error('The npm session file must not be a symbolic link.');
    const state = JSON.parse(fs.readFileSync(file, 'utf8'));
    const expected = locations(state.source);
    const fileMatches = process.platform === 'win32'
        ? path.resolve(file).toUpperCase() === expected.stateFile.toUpperCase()
        : path.resolve(file) === expected.stateFile;
    if (!fileMatches || state.endpoint !== expected.endpoint || state.protocol !== protocol ||
        !/^[a-f0-9]{64}$/.test(state.token) || !/^[a-f0-9]{32}$/.test(state.session)) {
        throw new Error('Invalid or incompatible npm session metadata. Let the previous session expire before retrying.');
    }
    return state;
}

function sameSession(file, state) {
    try { return readState(file).session === state.session; }
    catch { return false; }
}

function authorize(message, state) {
    if (message.protocol !== protocol || message.session !== state.session || typeof message.token !== 'string') return false;
    const token = Buffer.from(message.token, 'utf8');
    const expected = Buffer.from(state.token, 'utf8');
    return token.length === expected.length && crypto.timingSafeEqual(token, expected);
}

function serve(file) {
    const state = readState(file);
    if (Date.now() > state.launchDeadline) throw new Error('The npm launch lease has expired. Restart the backend.');
    let child;
    let stopping = false;
    let sequence = 0;
    let historyBytes = 0;
    let discarded = 0;
    let idleTimer;
    let idleDeadline = Date.now() + state.idleMilliseconds;
    const history = [];
    const announcements = [];
    const connections = new Set();

    function send(socket, message) {
        if (socket.destroyed) return;
        const line = JSON.stringify(message) + '\n';
        // Disconnect stalled readers instead of backpressuring the npm output pipes.
        if (socket.writableLength + Buffer.byteLength(line) > 2 * 1024 * 1024) { socket.destroy(); return; }
        socket.write(line);
    }

    function clients() {
        return [...connections].filter(socket => socket.attached && !socket.destroyed);
    }

    function scheduleIdle() {
        clearTimeout(idleTimer);
        if (stopping || clients().length) { idleDeadline = null; return; }
        if (idleDeadline === null) idleDeadline = Date.now() + state.idleMilliseconds;
        const remaining = idleDeadline - Date.now();
        if (remaining <= 0) { void stop('idle', 0); return; }
        idleTimer = setTimeout(scheduleIdle, Math.min(remaining, 2147483647));
    }

    function output(type, text) {
        if (!text.trim()) return;
        const plain = text.replace(/\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\))/g, '');
        if (text.length <= 8192 && /(?:^|\s)(?:(?:Local|Loopback)\s*:|(?:listening|running|started|available|ready)\s+(?:on|at)\s*:?)\s*https?:\/\//i.test(plain)) {
            if (!announcements.includes(text)) {
                if (announcements.length === 16) announcements.shift();
                announcements.push(text);
            }
        }
        const message = { type, sequence: ++sequence, text };
        const bytes = Buffer.byteLength(JSON.stringify({ ...message, history: true })) + 1;
        history.push({ message, bytes });
        historyBytes += bytes;
        while (history.length > 1000 || historyBytes > 1024 * 1024) {
            historyBytes -= history.shift().bytes;
            discarded++;
        }
        for (const socket of clients()) send(socket, message);
    }

    function capture(stream, type) {
        let line = '';
        let truncated = false;
        function emit() {
            output(type, line.replace(/\r$/, '') + (truncated ? ' [line truncated]' : ''));
            line = '';
            truncated = false;
        }
        stream.setEncoding('utf8');
        stream.on('data', chunk => {
            let offset = 0;
            while (offset < chunk.length) {
                const end = chunk.indexOf('\n', offset);
                const piece = chunk.slice(offset, end < 0 ? chunk.length : end);
                const available = 8192 - line.length;
                line += piece.slice(0, available);
                if (piece.length > available) truncated = true;
                if (end < 0) break;
                emit();
                offset = end + 1;
            }
        });
        stream.on('end', () => { if (line || truncated) emit(); });
        stream.on('error', error => output('stderr', error.message));
    }

    function groupExists() {
        if (!child?.pid) return false;
        try { process.kill(-child.pid, 0); return true; }
        catch (error) { if (error.code === 'ESRCH') return false; throw error; }
    }

    async function stop(reason, code) {
        if (stopping) return;
        stopping = true;
        clearTimeout(idleTimer);
        for (const socket of connections) if (socket.authenticated) send(socket, { type: 'stopping', reason, exitCode: code });
        if (process.platform !== 'win32' && child?.pid) {
            try {
                try { process.kill(-child.pid, 'SIGTERM'); }
                catch (error) { if (error.code !== 'ESRCH') throw error; }
                const deadline = Date.now() + 5000;
                while (groupExists() && Date.now() < deadline) await delay(100);
                if (groupExists()) process.kill(-child.pid, 'SIGKILL');
            }
            catch (error) { output('stderr', `Cannot terminate npm process group: ${error.message}`); code = 1; }
        }
        // On Windows the supervisor's non-inheritable job handle closes at process exit,
        // terminating every descendant, including shells left after npm itself exited.
        for (const socket of connections) {
            if (socket.authenticated) send(socket, { type: 'stopped', reason, exitCode: code });
            socket.end();
        }
        await Promise.race([
            Promise.all([...connections].map(socket => socket.destroyed ? Promise.resolve() :
                new Promise(resolve => socket.once('close', resolve)))),
            delay(500)
        ]);
        for (const socket of connections) socket.destroy();
        // Leave the authenticated rendezvous metadata for the next backend to reclaim under its
        // launch lock. Removing it before the endpoint closes would race a concurrent launch.
        server.close();
        process.exit(code);
    }

    function onMessage(socket, message) {
        if (!socket.authenticated) {
            if (!authorize(message, state)) { socket.destroy(); return; }
            socket.authenticated = true;
            clearTimeout(socket.authenticationTimer);
        }
        if (stopping) { send(socket, { type: 'stopping', reason: 'shutdown' }); return; }
        if (message.type === 'attach') {
            if (socket.attached) return;
            if (message.fingerprint !== state.fingerprint) {
                send(socket, { type: 'mismatch', clients: clients().length });
                return;
            }
            socket.attached = true;
            scheduleIdle();
            send(socket, { type: 'attached', protocol, session: state.session, announcements, discarded });
            for (const item of history) send(socket, { ...item.message, history: true });
            send(socket, { type: 'historyEnd', sequence });
        }
        else { send(socket, { type: 'error', message: 'Unknown supervisor command.' }); socket.end(); }
    }

    const server = net.createServer(socket => {
        connections.add(socket);
        socket.setEncoding('utf8');
        socket.authenticationTimer = setTimeout(() => socket.destroy(), 5000);
        let input = '';
        socket.on('data', chunk => {
            input += chunk;
            if (input.length > maxFrame) { socket.destroy(); return; }
            let end;
            while ((end = input.indexOf('\n')) >= 0) {
                const line = input.slice(0, end);
                input = input.slice(end + 1);
                let message;
                try { message = JSON.parse(line); }
                catch { socket.destroy(); return; }
                if (!message || typeof message !== 'object') { socket.destroy(); return; }
                onMessage(socket, message);
            }
        });
        socket.on('error', () => socket.destroy());
        socket.on('close', () => {
            clearTimeout(socket.authenticationTimer);
            connections.delete(socket);
            scheduleIdle();
        });
    });
    server.on('error', error => {
        // Never unlink an endpoint we failed to own; another supervisor may be listening.
        output('stderr', error.message);
        if (child) void stop('error', 1);
        else process.exit(1);
    });
    server.listen(state.endpoint, () => {
        if (!sameSession(file, state) || Date.now() > state.launchDeadline) {
            void stop('superseded', 1);
            return;
        }
        if (process.platform !== 'win32') fs.chmodSync(state.endpoint, 0o600);
        const temporary = file + '.' + state.session + '.tmp';
        try {
            fs.writeFileSync(temporary, JSON.stringify({ ...state, launchDeadline: 0 }), { mode: 0o600, flag: 'wx' });
            fs.renameSync(temporary, file);
        }
        finally { try { fs.unlinkSync(temporary); } catch {} }
        child = spawn(state.node, [state.npmCli, ...state.arguments], {
            cwd: state.source,
            env: { ...process.env, ...state.environment },
            stdio: ['ignore', 'pipe', 'pipe'],
            windowsHide: true,
            detached: process.platform !== 'win32'
        });
        capture(child.stdout, 'stdout');
        capture(child.stderr, 'stderr');
        child.on('error', error => { output('stderr', error.message); void stop('error', 1); });
        child.on('exit', code => { void stop('exit', code ?? 1); });
        scheduleIdle();
    });
    process.on('SIGTERM', () => { void stop('signal', 0); });
    process.on('SIGINT', () => { void stop('signal', 0); });
    process.on('uncaughtException', error => { output('stderr', error.message); void stop('error', 1); });
    process.on('unhandledRejection', error => { output('stderr', String(error)); void stop('error', 1); });
}

async function main() {
    const [command, ...args] = process.argv.slice(2);
    if (command === 'serve' && args.length === 1) { serve(path.resolve(args[0])); return; }
    if (command === 'launch' && args.length === 1 && process.platform === 'linux') {
        const child = spawn(process.execPath, [__filename, 'serve', path.resolve(args[0])], {
            detached: true, stdio: 'ignore', windowsHide: true
        });
        child.on('error', error => { console.error(error.message); process.exitCode = 1; });
        child.unref();
        return;
    }
    throw new Error('Invalid internal npm supervisor launch arguments.');
}

main().catch(error => { console.error(error.message); process.exitCode = 1; });
