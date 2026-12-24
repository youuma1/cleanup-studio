// CycloneDX inventory of locked application and UI build inputs, including
// optional platforms. No package execution, registry requests or SDK plugins.
import {readFileSync, writeFileSync} from 'node:fs'

const read = path => JSON.parse(readFileSync(path, 'utf8'))
const components = new Map()
function add(ecosystem, name, version, digest) {
  const encodedName = name.split('/').map(encodeURIComponent).join('/')
  const purl = 'pkg:' + ecosystem + '/' + encodedName + '@' + encodeURIComponent(version)
  const content = Buffer.from(digest, 'base64').toString('hex')
  if (!name || !version || content.length !== 128) throw Error('Invalid lock entry ' + purl)
  const existing = components.get(purl)
  if (existing && existing.hashes[0].content !== content) throw Error('Conflicting hashes for ' + purl)
  components.set(purl, {type:'library', name, version, purl, hashes:[{alg:'SHA-512', content}]})
}
for (const project of ['App', 'Core']) {
  for (const rid of ['', 'win-x64', 'win-arm64']) {
    const file = 'src/' + project + '/packages.' + (rid ? rid + '.' : '') + 'lock.json'
    const targets = read(file).dependencies
    const platforms = Object.keys(targets).filter(key => key.includes('/'))
    if (rid ? platforms.length !== 1 || !platforms[0].endsWith('/' + rid) : platforms.length)
      throw Error('Unexpected restore targets in ' + file)
    for (const target of Object.values(targets)) {
      for (const [name, pkg] of Object.entries(target)) {
        if (pkg.type !== 'Project') add('nuget', name, pkg.resolved, pkg.contentHash)
      }
    }
  }
}
const ui = read('ui/package-lock.json')
for (const [path, pkg] of Object.entries(ui.packages)) {
  if (!path) continue
  if (!pkg.integrity.startsWith('sha512-')) throw Error('Missing SHA-512 for ' + path)
  add('npm', pkg.name ?? path.split('node_modules/').pop(), pkg.version, pkg.integrity.slice(7))
}
const bom = {
  bomFormat:'CycloneDX', specVersion:'1.5', version:1,
  metadata:{component:{type:'application', name:'Cleanup Studio', version:ui.version,
    description:'Locked NuGet and npm inputs including build tools and optional platforms. Excludes SDK and operating system components.'}},
  components:[...components.values()]
}
writeFileSync(process.argv[2] === '-' ? 1 : process.argv[2], JSON.stringify(bom, null, 2) + '\n')
if (process.argv[2] !== '-') console.log('Locked components:', components.size)
