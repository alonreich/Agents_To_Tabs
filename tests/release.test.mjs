import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {repositories, trustedRun, distribute, needsRunner, windowsModules, checkTime, checkRegistration, assertionOffset} from '../build/official.mjs'

test('only consistent bounded GitHub time differences can adjust runner authentication', () => {
  const now = Date.UTC(2026,11,15,18)
  const sample = ms => ({headers:'Date: ' + new Date(now + ms).toUTCString(),now})
  for (const ms of [3600000,-3600000,0]) {
    assert.equal(assertionOffset(sample(ms-1000),sample(ms)),ms)
  }
  assert.equal(assertionOffset(sample(0),sample(-1000)),0)
  assert.throws(() => assertionOffset(sample(0),sample(3600000)))
  assert.throws(() => assertionOffset(sample(7200000),sample(7200000)))
  assert.throws(() => assertionOffset(sample(0),{headers:'',now}))
})

test('clock skew stops runner setup before GitHub rejects credentials', () => {
  const now = Date.now()
  const headers = 'HTTP/2 200\r\nDate: ' + new Date(now).toUTCString() + '\r\n'
  checkTime(headers,now)
  assert.throws(() => checkTime(headers,now - 3600000))
  assert.throws(() => checkTime('',now))
})

test('only this projects idle ephemeral registration can be recovered', () => {
  const name = 'ATT-' + 'a'.repeat(12)
  const local = {agentId:1,agentName:name,ephemeral:true,gitHubUrl:'source'}
  const remote = {id:1,name,status:'offline',busy:false,labels:[{name:'agents-to-tabs-' + 'a'.repeat(40)}]}
  checkRegistration(local,remote,'source')
  for (const change of [{busy:true},{status:'online'},{id:2},{labels:[]}]) {
    assert.throws(() => checkRegistration(local,{...remote,...change},'source'))
  }
  assert.throws(() => checkRegistration({...local,ephemeral:false},remote,'source'))
  assert.throws(() => checkRegistration(local,remote,'other'))
})

test('pending workflows can have queued jobs and only one runner starts', () => {
  for (const status of ['pending','queued','in_progress','requested']) {
    assert.ok(needsRunner({status},false))
    assert.ok(!needsRunner({status},true))
  }
  assert.ok(!needsRunner({status:'completed'},false))
})

test('Windows signing uses the native module path even under PowerShell Core', () => {
  const env = windowsModules({SystemRoot:'Windows',PSMODULEPATH:'Core',other:'keep'})
  assert.equal(env.other,'keep')
  assert.equal(env.PSMODULEPATH,undefined)
  assert.match(env.PSModulePath,/WindowsPowerShell[\\/]v1\.0[\\/]Modules$/)
})

test('only the private source can receive git pushes', () => {
  const source = {id:1496388528,private:true,visibility:'private',clone_url:'source'}
  const pub = {id:1498100163,private:false,visibility:'public'}
  repositories(source,pub,'source','source')
  assert.throws(() => repositories(source,pub,'source','public'))
  assert.throws(() => repositories({...source,private:false},pub,'source','source'))
  assert.throws(() => repositories(source,{...pub,id:123},'source','source'))
})

test('CI must be the exact main commit in the source repository', () => {
  const job = {head_branch:'main',head_sha:'abc',head_repository:{id:2},path:'.github/workflows/ci.yml',event:'push'}
  assert.ok(trustedRun(job,'abc',2))
  assert.ok(!trustedRun(job,'old',2))
  assert.ok(!trustedRun(job,'abc',3))
  for (const change of [{event:'pull_request'},{head_branch:'other'},{path:'other'}]) {
    assert.ok(!trustedRun({...job,...change},'abc',2))
  }
})

const asset = {name:'Agents_To_Tabs.msi',state:'uploaded',digest:'sha256:good'}
const draft = {tag_name:'v1',target_commitish:'6ddfe79e1cfd384167e4e5bd3c05fecb0a201c51',body:'notes',draft:true,assets:[]}

test('a new public release goes through a verified draft and retry is read only', async () => {
  let state
  const calls = []
  const api = {
    read: () => state,
    create() { calls.push('draft'); state = {...draft} },
    upload() { calls.push('upload'); state.assets = [asset] },
    promote() { calls.push('publish'); state.draft = false }
  }
  for (const readonly of [false,false,true]) assert.equal(await distribute(api,'v1','good','notes',readonly),asset)
  assert.deepEqual(calls,['draft','upload','publish'])
})

test('an interrupted upload resumes without replacing an asset', async () => {
  const state = {...draft,assets:[asset]}
  const api = {read:()=>state,promote(){ state.draft = false }}
  assert.equal(await distribute(api,'v1','good','notes',false),asset)
})

test('delayed GitHub reads complete in one run without repeating any write', async () => {
  const uploaded = {...draft,assets:[asset]}
  const states = [undefined,undefined,draft,draft,undefined,uploaded,uploaded,{...uploaded,draft:false}]
  const calls = []
  const api = {
    read:()=>states.shift(), pause:async()=>{},
    create:()=>calls.push('create'),upload:()=>calls.push('upload'),promote:()=>calls.push('publish')
  }
  assert.equal(await distribute(api,'v1','good','notes',false),asset)
  assert.deepEqual(calls,['create','upload','publish'])
  assert.equal(states.length,0)
})

test('an invisible draft times out safely after a single create', async () => {
  let writes = 0
  const api = {read:()=>undefined,pause:async()=>{},create:()=>writes++}
  await assert.rejects(distribute(api,'v1','good','notes',false),/not confirmed/)
  assert.equal(writes,1)
})

test('wrong digest, extra files, unexpected draft and read-only mode cannot publish', async () => {
  let publishes = 0
  for (const change of [{assets:[asset,asset]},{assets:[{...asset,name:'source.zip'}]},{assets:[{...asset,digest:'sha256:wrong'}]},{body:'changed'},{target_commitish:'private'},{tag_name:'v2'},{prerelease:true},{}]) {
    const api = {read:()=>({...draft,assets:[asset],...change}),promote(){ publishes++ }}
    await assert.rejects(distribute(api,'v1','good','notes',!Object.keys(change).length))
  }
  assert.equal(publishes,0)
})

test('a dev MSI replaces every file of a newer release it downgrades', () => {
  const wxs = readFileSync(new URL('../installer/Package.wxs', import.meta.url), 'utf8')
  const dev = wxs.slice(wxs.indexOf('$(DevChannel) = "yes"'), wxs.indexOf('<?else?>'))
  assert.match(dev, /<MajorUpgrade AllowDowngrades="yes" \/>/)
  assert.match(dev, /<Property Id="REINSTALLMODE" Value="amus" \/>/)
  assert.doesNotMatch(wxs.slice(wxs.indexOf('<?else?>')), /REINSTALLMODE/)
})
