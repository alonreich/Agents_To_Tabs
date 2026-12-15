import { spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { copyFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { setTimeout as wait } from 'node:timers/promises'

const filename = 'Agents_To_Tabs.msi'
const installer = 'compiled/' + filename
const publicCommit = '6ddfe79e1cfd384167e4e5bd3c05fecb0a201c51'
const workflow = '.github/workflows/ci.yml'
const label = 'Windows offline suite'
const git = (...args) => run('git', args)
const gh = (...args) => run('gh', args)
const api = path => JSON.parse(gh('api', path))
const ps = file => run('powershell.exe', ['-NoProfile','-ExecutionPolicy','Bypass','-File',file], {stdio:'inherit',env:windowsModules(process.env)})
const hash = data => createHash('sha256').update(data).digest('hex')
const check = (ok, message) => { if (!ok) throw Error(message) }

export function windowsModules(env) {
  const clean = Object.fromEntries(Object.entries(env).filter(([name]) => name.toUpperCase() !== 'PSMODULEPATH'))
  clean.PSModulePath = join(env.SystemRoot,'System32','WindowsPowerShell','v1.0','Modules')
  return clean
}

function run(program, args, options = {}) {
  const result = spawnSync(program, args, {encoding:'utf8', timeout:120000, ...options})
  if (result.error) throw result.error
  check(result.status === 0, program + ' failed. ' + (result.stderr || '').trim())
  return result.stdout?.trim()
}

export function repositories(source, downloads, origin, push) {
  check(source.id === 1496388528 && source.private && source.visibility === 'private', 'Expected the private source repository')
  check(downloads.id === 1498100163 && downloads.visibility === 'public' && !downloads.private, 'Unexpected downloads repository')
  check([source.clone_url,source.ssh_url].includes(origin) && push === origin, 'Check origin and its push destination')
}

function preflight() {
  check(!git('status','--porcelain') && git('branch','--show-current') === 'main', 'Commit and push a clean main first')
  const source = api('repos/{owner}/{repo}')
  const downloads = api('repos/{owner}/Agents_To_Tabs_Downloads')
  repositories(source, downloads, git('remote','get-url','origin'), git('remote','get-url','--push','--all','origin'))
  const sha = git('rev-parse','HEAD')
  check(api('repos/' + source.full_name + '/commits/main').sha === sha, 'Local and private main must match')
  check(api('repos/' + downloads.full_name + '/commits/main').sha === publicCommit, 'Review the changed public README commit before release')
  return {source, pub:downloads.full_name, sha}
}

export function trustedRun(job, sha, id) {
  return job?.head_sha === sha && job.head_branch === 'main' && job.path === workflow &&
    job.head_repository?.id === id && ['push','workflow_dispatch'].includes(job.event)
}

export function checkTime(headers, now) {
  const server = Date.parse(headers.match(/^date:\s*(.+)$/im)?.[1])
  check(Math.abs(server-now) < 180000, 'Runner time differs from GitHub or could not be checked.')
}

export function assertionOffset(first, second) {
  const delta = ({headers,now}) => Date.parse(headers.match(/^date:\s*(.+)$/im)?.[1]) - now
  const offset = delta(second)
  check(Math.abs(delta(first)-offset) < 10000 && Math.abs(offset) <= 3900000, 'Unreliable GitHub clock samples')
  const correction = Math.abs(offset) < 180000 ? 0 : offset
  checkTime(second.headers,second.now + correction)
  return correction
}

function prepareRunner(base, cwd) {
  const rev = '13844c3ec5197013b6e4d18e8931a5abaf4d6c37'
  const zip = join(base,'runner.zip')
  const archive = join(cwd,'runner-source.tar.gz')
  check(hash(readFileSync(zip)) === '49e22434985b55afba13e17301bdb2a67eee043f5528f65f261a6e7dda2bfded','Unexpected runner archive')
  mkdirSync(cwd,{recursive:true})
  const opts = {cwd,stdio:'inherit'}
  if (!existsSync(archive)) run('curl.exe',['-fsSL','--max-time','90','https://codeload.github.com/actions/runner/tar.gz/' + rev,'-o',archive],opts)
  check(hash(readFileSync(archive)) === 'ef5581a5195b77fc8a6b5c29575dbc1d4eba70581eaf37133dd591447168f77e','Unexpected runner source archive')
  run('tar.exe',['-xf',zip],opts)
  run('tar.exe',['-xf',archive,'--strip-components=2','runner-' + rev + '/src/Sdk'],opts)
  const project = join(cwd,'Sdk','Sdk.csproj')
  const assertion = join(cwd,'Sdk','WebApi','WebApi','OAuth','VssOAuthJwtBearerAssertion.cs')
  const original = readFileSync(assertion,'utf8')
  const line = 'var nowUtc = DateTime.UtcNow;'
  check(original.split(line).length === 2,'Unexpected OAuth source')
  writeFileSync(assertion,original.replace(line,'var nowUtc = DateTime.UtcNow.AddMilliseconds(System.Int32.Parse(System.Environment.GetEnvironmentVariable("ATT_GITHUB_OFFSET_MS"), System.Globalization.CultureInfo.InvariantCulture));'))
  writeFileSync(project,readFileSync(project,'utf8').replace(/<PackageReference Include="([^"]+)" Version="11\.0\.1" \/>/g,'<Reference Include="../bin/$1.dll" />'))
  run('dotnet',['build',project,'-c','Release','-p:RuntimeIdentifiers=win-x64','-p:Version=2.339.0','-v:q'],opts)
  copyFileSync(join(cwd,'Sdk','bin','Release','net8.0','Sdk.dll'),join(cwd,'bin','Sdk.dll'))
}

export function checkRegistration(local, remote, url) {
  check(local.ephemeral === true && local.gitHubUrl === url && local.agentId === remote.id &&
    local.agentName === remote.name && /^ATT-[a-f0-9]{12}$/.test(remote.name) &&
    remote.status === 'offline' && remote.busy === false &&
    remote.labels.some(l => /^agents-to-tabs-[a-f0-9]{40}$/.test(l.name) && l.name.slice(15,27) === remote.name.slice(4)),
    'Runner is active or belongs to another configuration')
}

function startRunner(source, sha) {
  const base = join(process.env.LOCALAPPDATA, 'ATT-CI-2.339.0')
  const endpoint = 'repos/' + source.full_name + '/actions/runners'
  const sample = path => ({headers:gh('api','-i','-H','Cache-Control: no-cache',path),now:Date.now()})
  const measure = () => assertionOffset(sample(endpoint),sample('repos/' + source.full_name))
  let offset = measure()
  const cwd = offset ? base + '-utc' : base
  if (offset) {
    console.log('Using GitHub server time for runner OAuth only')
    prepareRunner(base,cwd)
    offset = measure()
  }
  const exe = join(cwd,'bin','Runner.Listener.exe')
  check(existsSync(exe), 'Expected GitHub Actions runner in ' + cwd)
  const opts = {cwd,stdio:'inherit',env:{...process.env,ATT_GITHUB_OFFSET_MS:String(offset)}}
  const registration = join(cwd,'.runner')
  const tokenEnv = kind => ({...opts,env:{...opts.env,ACTIONS_RUNNER_INPUT_TOKEN:JSON.parse(gh('api','-X','POST',endpoint + '/' + kind + '-token')).token}})
  if (existsSync(registration)) {
    const local = JSON.parse(readFileSync(registration,'utf8').replace(/^\uFEFF/,''))
    check(Number.isInteger(local.agentId), 'Invalid runner ID')
    const remote = api(endpoint + '/' + local.agentId)
    checkRegistration(local,remote,source.html_url)
    if (!remote.labels.some(l => l.name === 'agents-to-tabs-' + sha)) {
      run(exe,['remove','--unattended'],tokenEnv('remove'))
    }
  }
  if (!existsSync(registration)) {
    run(exe, ['configure','--unattended','--ephemeral','--url',source.html_url,'--name','ATT-' + sha.slice(0,12),'--labels','agents-to-tabs-' + sha,'--work','_work'],tokenEnv('registration'))
  }
  run(exe, ['run'], {...opts,timeout:35*60*1000})
}

export function needsRunner(job, started) {
  return !started && ['pending','queued','requested','in_progress'].includes(job.status)
}

async function ci({source, sha}) {
  const base = 'repos/' + source.full_name + '/actions/'
  const runs = () => api(base + 'workflows/ci.yml/runs?branch=main&head_sha=' + sha).workflow_runs.find(r => trustedRun(r,sha,source.id))
  let job = runs()
  for (let i=0; !job && i<4; i++) {
    await wait(3000)
    job = runs()
  }
  if (!job || (job.status === 'completed' && job.conclusion !== 'success')) {
    gh('workflow','run','ci.yml','-R',source.full_name,'--ref','main')
    const previous = job?.id
    for (let i=0; i<20; i++) {
      await wait(3000)
      job = runs()
      if (job && job.id !== previous) break
    }
    check(job && job.id !== previous, 'New CI run missing')
  }
  console.log('Checking ' + job.html_url)
  let started = false
  const deadline = Date.now() + 38*60*1000
  while (job.status !== 'completed' && Date.now() < deadline) {
    if (needsRunner(job,started)) {
      const jobs = api(base + 'runs/' + job.id + '/jobs').jobs
      if (jobs.length) {
        check(jobs.length === 1 && jobs[0].name === label && jobs[0].labels.includes('agents-to-tabs-' + sha) && jobs[0].labels.includes('self-hosted'), 'Unexpected runner request')
        if (jobs[0].status === 'queued') {
          started = true
          startRunner(source, sha)
        }
      }
    }
    await wait(5000)
    job = api(base + 'runs/' + job.id)
  }
  check(trustedRun(job,sha,source.id) && job.conclusion === 'success', 'CI did not pass')
  const jobs = api(base + 'runs/' + job.id + '/jobs').jobs
  check(jobs.length === 1 && jobs[0].name === label && jobs[0].conclusion === 'success', 'Missing successful Windows suite')
  check(preflight().sha === sha, 'Source changed during CI')
}

export function verifyRelease(release, tag, digest, target, draft) {
  check(release?.tag_name === tag && release.draft === draft && !release.prerelease, 'Unexpected release state')
  if (target) check(release.target_commitish === target, 'Unsafe public target')
  const [asset] = release.assets
  check(release.assets.length === 1 && asset.name === filename && asset.state === 'uploaded' && asset.digest === 'sha256:' + digest, 'Expected only the verified MSI')
  return asset
}

function currentTag() {
  const tag = 'v' + readFileSync('version.txt','utf8').trim()
  check(/^v\d+\.\d+\.\d+\.\d+$/.test(tag), 'Invalid release version')
  return git('tag','--points-at','HEAD').split(/\r?\n/).includes(tag) ? tag : null
}

function release(repo, tag) {
  return api('repos/' + repo + '/releases?per_page=100').find(r => r.tag_name === tag)
}

async function readAfterWrite(read, ready, pause) {
  for (let attempt=0; attempt<11; attempt++) {
    if (attempt) await pause(3000)
    const state = read()
    if (state && ready(state)) return state
  }
  throw Error('GitHub has not confirmed the release update. Rerun build.cmd on the same tag.')
}

export async function distribute({read,create,upload,promote,pause=wait}, tag, digest, notes, readonly) {
  let out = read()
  if (!out && !readonly) {
    create()
    out = await readAfterWrite(read, () => true, pause)
  }
  if (out?.draft && !readonly) {
    const validate = state => check(state.tag_name === tag && state.draft && !state.prerelease &&
      state.target_commitish === publicCommit && state.body.replaceAll('\r','').trim() === notes, 'Unexpected draft target or notes')
    validate(out)
    if (!out.assets.length) {
      upload()
      out = await readAfterWrite(read, state => state.assets.length && state.assets[0].state !== 'starter', pause)
      validate(out)
    }
    verifyRelease(out,tag,digest,publicCommit,true)
    promote()
    out = await readAfterWrite(read, state => !state.draft, pause)
  }
  return verifyRelease(out,tag,digest,publicCommit,false)
}

async function publish({source,pub,sha}, tag, readonly) {
  check(tag && git('ls-remote','origin','refs/tags/' + tag + '^{}').split(/\s/)[0] === sha, 'Expected a pushed annotated release tag')
  ps('build/verify-installer.ps1')
  const digest = hash(readFileSync(installer))
  verifyRelease(release(source.full_name,tag),tag,digest,null,false)
  const notes = 'Windows x64 installer. The certificate is self-signed. Windows may show an unknown publisher warning.\n\nSHA-256 ' + digest
  const asset = await distribute({
    read: () => release(pub,tag),
    create: () => gh('release','create',tag,'--repo',pub,'--draft','--target',publicCommit,'--title','Agents To Tabs ' + tag,'--notes',notes),
    upload: () => gh('release','upload',tag,installer,'--repo',pub),
    promote() {
      check(preflight().sha === sha, 'Source changed before publication')
      gh('release','edit',tag,'--repo',pub,'--draft=false','--latest')
    }
  },tag,digest,notes,readonly)
  check(api('repos/' + pub + '/commits/' + tag).sha === publicCommit, 'Wrong public tag')
  const url = 'https://github.com/' + pub + '/releases/download/' + tag + '/' + filename
  check(asset.browser_download_url === url, 'Unexpected download location')
  const response = await fetch(url,{signal:AbortSignal.timeout(120000)})
  check(response.ok && hash(Buffer.from(await response.arrayBuffer())) === digest, 'Anonymous download verification failed')
  console.log('Verified public installer ' + url + '\nSHA-256 ' + digest)
}

async function main(mode) {
  const context = preflight()
  const tag = currentTag()
  if (mode === '--verify') {
    const version = 'v' + readFileSync('version.txt','utf8').trim()
    return publish({...context,sha:git('rev-parse',version + '^{}')},version,true)
  }
  await ci(context)
  if (mode === '--ci-only') return
  check(!mode, 'Unknown release option')
  if (!tag || !release(context.source.full_name,tag) || release(context.source.full_name,tag).draft) {
    if (tag) ps('build/verify-installer.ps1')
    run('powershell.exe',['-NoProfile','-ExecutionPolicy','Bypass','-File','build/Bootstrap.ps1','-Command','build'],{stdio:'inherit',timeout:60*60*1000})
  }
  const stamped = preflight()
  if (stamped.sha !== context.sha) await ci(stamped)
  await publish(stamped,currentTag(),false)
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) main(process.argv[2]).catch(error => { console.error(error.message); process.exitCode = 1 })
