// Build the adapter against a private pipe so no calls ever reach the desktop app.
const assert = require('node:assert/strict');
const { spawn, execFileSync } = require('node:child_process');
const { once } = require('node:events');
const fs = require('node:fs');
const path = require('node:path');
const net = require('node:net');
const { randomUUID } = require('node:crypto');

async function verify() {
    const nonce = randomUUID();
    const pipe = 'RingAlarm.verify.' + nonce;
    const exe = path.join(__dirname, nonce + '.exe');
    const host = path.join(__dirname, nonce + '-host.exe');
    const source = path.join(__dirname, nonce + '.cs');
    const compiler = path.join(process.env.SystemRoot, 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
    const calls = [];
    const server = net.createServer(socket => {
        socket.setEncoding('utf8');
        let line = '';
        socket.on('data', chunk => {
            line += chunk;
            if (!line.includes('\n')) return;
            const call = JSON.parse(line);
            calls.push(call);
            const reply = call.tool === 'alarm_get'
                ? {error: 'NOT_FOUND', message: 'No such alarm.'}
                : {label: call.arguments.label, id: 'mock-id'};
            socket.end(JSON.stringify(reply) + '\n');
        });
    });
    try {
        fs.writeFileSync(source, 'namespace RingAlarm { static class PipeName { public const string Value = "' + pipe + '"; } }');
        execFileSync(compiler, ['/nologo', '/r:System.Web.Extensions.dll', '/out:' + exe, source, path.join(__dirname,'Server.cs')]);
        server.listen('\\\\.\\pipe\\' + pipe);
        await once(server,'listening');
        const proc = spawn(exe, [], {timeout: 13000});
        const done = once(proc, 'exit');
        let output = '';
        proc.stdout.setEncoding('utf8');
        proc.stdout.on('data', chunk => output += chunk);
        const meta = {
            'io.modelcontextprotocol/protocolVersion': '2026-07-28',
            'io.modelcontextprotocol/clientCapabilities': {},
            'io.modelcontextprotocol/clientInfo': { name: 'verify', version: '1.0' }
        };
        const request = (id, method, params) => JSON.stringify({jsonrpc: '2.0', id, method, params}) + '\n';
        const creation = {request_id: nonce, label: 'Café ⏰', schedule: {kind: 'weekly', time: '08:30', days: [1,3,5]}};
        proc.stdin.end([
            '{\n',
            request(1, 'initialize', {protocolVersion:'2025-11-25',clientInfo:{name:'verify',version:'1'},capabilities:{}}),
            request(undefined, 'notifications/initialized'),
            request(2, 'tools/list'),
            request(3, 'tools/call', {name:'alarm_create', arguments:creation}),
            request(4, 'server/discover', {_meta:meta}),
            request(5, 'tools/call', {_meta:meta, name:'alarm_get', arguments:{id:'missing'}}),
            request(6, 'tools/call', {_meta:meta, name:'alarm_delete'}),
            request(7, 'ping', {_meta:{...meta,'io.modelcontextprotocol/protocolVersion':'2100-01-01'}}),
            request(8, 'tools/list', {_meta:meta})
        ].join(''));
        const [code] = await done;
        assert.equal(code,0);
        const replies = output.trim().split('\n').map(line => JSON.parse(line));
        assert.equal(replies.length,9);
        const byId = Object.fromEntries(replies.map(r => [r.id,r]));
        assert.equal(byId.null.error.code,-32700);
        assert.equal(byId[1].result.protocolVersion,'2025-11-25');
        assert.deepEqual(byId[2].result.tools.map(t => t.name), ['alarm_create','alarm_list','alarm_get']);
        assert.equal(byId[3].result.structuredContent.label, creation.label);
        assert.deepEqual(JSON.parse(byId[3].result.content[0].text),byId[3].result.structuredContent);
        assert.equal(byId[4].result._meta['io.modelcontextprotocol/serverInfo'].name,'ring-alarm');
        assert.equal(byId[5].result.isError,true);
        assert.equal(byId[5].result.structuredContent.error,'NOT_FOUND');
        assert.equal(byId[6].error.code,-32602);
        assert.equal(byId[7].error.code,-32022);
        assert.equal(byId[8].result.resultType,'complete');
        assert.deepEqual(calls,[{tool:'alarm_create',arguments:creation},{tool:'alarm_get',arguments:{id:'missing'}}]);
        await new Promise(resolve => server.close(resolve));
        fs.appendFileSync(source, `
namespace RingAlarm {
    static class VerifyHost {
        static int Main() {
            using (var host = new PipeHost(line => line)) {
                for (int i = 0; i < 25; i++) if (!PipeHost.ShowExisting()) return 1;
                return 0;
            }
        }
    }
}`);
        execFileSync(compiler, ['/nologo', '/out:' + host, source, path.join(__dirname,'../desktop/PipeHost.cs')]);
        execFileSync(host, [], {timeout:15000});
        console.log('Passed MCP protocol and isolated pipe checks.');
    } finally {
        if (server.listening) server.close();
        for (const file of [source,exe,host]) if (fs.existsSync(file)) fs.unlinkSync(file);
    }
}
verify().catch(error => { console.error(error); process.exitCode = 1; });
