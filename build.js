const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {spawnSync} = require('node:child_process');
process.chdir(__dirname);
const native = process.argv.includes('--native');
const test = process.argv.includes('--test');
const csc = path.join(process.env.WINDIR, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe');
for(const dir of ['.build','dist']) fs.mkdirSync(dir,{recursive:true});
function run(exe, args, options={}) {
    const result = spawnSync(exe,args,{stdio:'inherit',...options});
    if (result.error) throw result.error;
    if (result.status !== 0) throw Error(exe+' exited with '+result.status);
}
const cache = path.resolve('.build');
// Blood rejects a cache directory inside a Git checkout.
const env = {...process.env, BLOOD_CACHE_DIR:process.env.BLOOD_CACHE_DIR || path.join(os.tmpdir(),'ring-alarm-blood-cache'), LOCALAPPDATA:cache};
const share = path.join(process.env.LOCALAPPDATA,'Programs/Blood/share/blood');
if(!env.BLOOD_STD_STORE && fs.existsSync(share)) {
    const store = fs.readdirSync(share).find(x=>x.startsWith('std-store-0.0.26-'));
    if(store) env.BLOOD_STD_STORE = path.join(share,store);
}
const blood = (...args) => run('blood',args,{cwd:'engine',env});
blood('check');
if(native) {
    blood('test');
    blood('build','engine','--emit','cdylib','--emit-header','..\\.build\\ring.h','-o','..\\dist\\ring.dll');
} else require('./tools/portable.js');
const common = ['/nologo','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll'];
const desktop = [...common,'desktop\\*.cs','/win32icon:.build\\RingAlarm.ico','/win32manifest:desktop\\app.manifest',
    native?'/define:NATIVE_BLOOD':'.build\\Rules.cs'];
run(csc,[...common,'/out:.build\\Icon.exe','tools\\Icon.cs']);
run('.build/Icon.exe',[]);
run(csc,['/target:winexe','/out:dist\\RingAlarm.exe',...desktop]);
run(csc,[...common,'/out:dist\\RingAlarm.Mcp.exe','desktop\\PipeName.cs','mcp\\Server.cs']);
if(test) {
    run(csc,['/define:CHECK','/main:RingAlarm.Check','/out:.build\\Check.exe',...desktop,'tests\\Check.cs']);
    run(csc,[...common,'/define:CHECK','/out:.build\\Agent.exe','desktop\\PipeName.cs','mcp\\Server.cs']);
    if(native) fs.copyFileSync('dist/ring.dll','.build/ring.dll');
    run('.build/Check.exe',[]);
    run(process.execPath,['mcp/verify.js']);
}
if(fs.existsSync('README.md')) {
    fs.copyFileSync('mcp/README.md','dist/MCP.md');
    run('powershell.exe',['-NoProfile','-Command','Compress-Archive -Path dist/RingAlarm.exe,dist/RingAlarm.Mcp.exe,README.md,dist/MCP.md'+(native?',dist/ring.dll':'')+' -DestinationPath dist/RingAlarm-win-x64.zip -Force']);
}
console.log('Built dist/RingAlarm.exe and dist/RingAlarm.Mcp.exe ('+(native?'native':'portable')+')');
