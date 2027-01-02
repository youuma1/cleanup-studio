# Windows PowerShell 5.1, Python and PyYAML. No build or network access.
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $files=@(git ls-files -- '*.ps1')
    if($LASTEXITCODE){throw 'Cannot enumerate scripts'}
    $blocked='\.ArgumentList\b|-EncodedCommand\b|\bAdd-Type\b|\bCreateProcessW\b'
    $audit=Get-Content -LiteralPath 'src/App/MaintenanceAudit.cs' -Raw -Encoding UTF8
    if($audit -match $blocked){throw 'Unsupported audit script construct'}
    foreach($file in $files){
        $tokens=$null
        $errors=$null
        $ast=[Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $file).Path,[ref]$tokens,[ref]$errors)
        if($errors.Count){throw "$file $errors"}
        if($file -match '^(src/|scripts/)' -and (($tokens | Where-Object Kind -ne Comment | ForEach-Object Text) -join '') -match $blocked){
            throw "Unsupported helper construct in $file"
        }
    }
    @'
import json, re, subprocess, xml.etree.ElementTree as ET
from pathlib import Path
from urllib.parse import unquote, urlsplit
import yaml

files=[Path(p) for p in subprocess.check_output(['git','ls-files','-z']).decode().split(chr(0)) if p]
def read(p):
    return Path(p).read_text('utf-8-sig')
def require(test, name):
    if not test: raise ValueError(str(name))
def unique(pairs):
    result=dict(pairs)
    require(len(result)==len(pairs),'duplicate key')
    return result
version=ET.parse('Directory.Build.props').findtext('.//Version')
require(re.fullmatch(r'\d+\.\d+\.\d+',version),'invalid release version')
checker=read('src/Core/ReleaseChecker.cs')
comparison=re.search(r'\bconst\s+string\s+CurrentVersion\s*=\s*"([^"]+)"\s*;',checker)
if comparison:
    require(comparison[1]==version,'ReleaseChecker comparison version must match Directory.Build.props')
manifest=ET.parse('src/App/app.manifest')
require(manifest.find('.//{*}assemblyIdentity').get('version')==version+'.0','app.manifest')
require(manifest.find('.//{*}requestedExecutionLevel').get('level')=='asInvoker','execution level')
counts=dict(json=0,yaml=0,workflows=0,links=0,iss=0)
class UniqueYaml(yaml.BaseLoader):
    pass
UniqueYaml.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG,
    lambda loader,node:unique(loader.construct_pairs(node)))
for p in files:
    name=p.as_posix()
    if name=='docs/demo/index.html': continue
    ext=p.suffix.lower()
    if ext not in ('.md','.html','.json','.iss','.yml','.yaml') and name!='llms.txt': continue
    s=read(p)
    if ext=='.json':
        obj=json.loads(s,object_pairs_hook=unique)
        counts['json']+=1
        if name.startswith(('ui/package','packaging/scoop/')):
            require(obj['version']==version,p)
            if 'packages' in obj: require(obj['packages']['']['version']==version,p)
    if ext in ('.yaml','.yml'):
        obj=yaml.load(s,Loader=UniqueYaml)
        require(isinstance(obj,dict),p)
        counts['yaml']+=1
        if name.startswith('packaging/winget/'): require(obj['PackageVersion']==version,p)
        if name.startswith('.github/workflows/'):
            counts['workflows']+=1
            require('on' in obj and isinstance(obj.get('jobs'),dict),p)
            for job in obj['jobs'].values():
                for step in job.get('steps',[]):
                    if 'uses' in step: require(re.fullmatch(r'[^@]+@[0-9a-f]{40}',step['uses']),step['uses'])
    if ext=='.iss':
        counts['iss']+=1
        require(re.findall(r'#define AppVersion "([^"]+)"',s)==[version],p)
        require(all(k in s for k in ('[Setup]','[Files]','[Code]','AppVersion={#AppVersion}')),p)
        for mask in re.findall(r'Source: "{#RepoRoot}\\([^"]+)"',s):
            require(any(Path('.').glob(mask)),mask)
    if name.startswith('packaging/'):
        require(all(v==version for v in re.findall(r'releases/(?:download|tag)/v(\d+\.\d+\.\d+)',s)),p)
    if name.startswith('README') or name=='docs/index.html':
        require(version in s and set(re.findall(r'CleanupStudio-([\d.]+)-Setup',s))=={version},p)
        require(all(v==version for v in re.findall(r'(?:releases/download/v|softwareVersion": ")(\d+\.\d+\.\d+)',s)),p)
    if ext in ('.md','.html') or name=='llms.txt':
        links=re.findall(r'''(?:href|src)=["']([^"']+)["']''',s)
        if ext!='.html': links+=re.findall(r'\]\(([^)\s]+)\)',s)
        for link in links:
            url=urlsplit(link)
            if url.scheme or url.netloc: continue
            target=p.parent/unquote(url.path).lstrip('/') if url.path else p
            require(target.exists(),(name,link))
            if url.fragment and target.as_posix()=='docs/demo/index.html':
                require("'#"+url.fragment+"'" in read('ui/demo/entry.ts'),(name,link))
            elif url.fragment and target.suffix=='.html':
                require('id="'+url.fragment+'"' in read(target),(name,link))
            counts['links']+=1
for name in ['README.md','README.ru.md','docs/index.html','docs/demo/index.html','installer/CleanupStudio.iss',
             'ui/package.json','ui/package-lock.json','packaging/scoop/cleanup-studio.json']:
    require(Path(name).is_file(),name)
require(len(list(Path('packaging/winget').glob('*.yaml')))>=3,'missing WinGet manifests')
require(re.findall(r'<title>Cleanup Studio v(\d+\.\d+\.\d+)',read('docs/demo/index.html'))==[version],'built demo version')
require(re.findall(r"^\s*theme:[^\r\n]*\bversion:'(\d+\.\d+\.\d+)'",read('ui/demo/rpc.ts'),re.M)==[version],'demo runtime version')
lite=read('tests/Lite.ps1')
require(re.findall(r'^\$limit=(\d+)$',lite,re.M)==['1400000'] and '$size -ge $limit' in lite,'exclusive Lite budget')
for path in ['.github/workflows/ci.yml','.github/workflows/release.yml']:
    workflow=read(path)
    require(r'.\tests\Lite.ps1' in workflow and 'global-json-file: global.json' in workflow,path)
print(version,counts)
'@ | python -B -
    if($LASTEXITCODE){throw 'Metadata checks failed'}
    git diff --check
    if($LASTEXITCODE){throw 'Working tree whitespace'}
    git diff --cached --check
    if($LASTEXITCODE){throw 'Index whitespace'}
    Write-Host "PASS ($($files.Count) PowerShell ASTs)"
} finally {Pop-Location}
