# Windows PowerShell 5.1, Python and PyYAML. No build or network access.
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $mainCommit=git rev-parse --short main
    if($LASTEXITCODE){throw 'Cannot determine main commit'}
    $releaseCommit=git rev-parse --short 'v2.4.0^{commit}'
    if($LASTEXITCODE){throw 'Cannot determine release commit'}
    Write-Host "main $mainCommit | v2.4.0 $releaseCommit"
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
    require(len(result)==len(pairs),'duplicate JSON key')
    return result
version=ET.parse('Directory.Build.props').findtext('.//Version')
require(version=='2.4.0','unexpected release baseline')
manifest=ET.parse('src/App/app.manifest')
require(manifest.find('.//{*}assemblyIdentity').get('version')==version+'.0','app.manifest')
require(manifest.find('.//{*}requestedExecutionLevel').get('level')=='asInvoker','execution level')
counts=dict(json=0,yaml=0,links=0,iss=0)
for p in files:
    name=p.as_posix()
    if name=='docs/demo/index.html': continue
    ext=p.suffix.lower()
    if ext not in ('.md','.html','.json','.iss','.yml','.yaml','.ps1','.py','.cs','.mjs','.ts','.svelte','.props','.csproj'): continue
    s=read(p)
    if name!='CHANGELOG.md':
        require(not re.search(r'(?<!\d)1[ ,_\u00a0]?(?:250|400)[ ,_\u00a0]?000(?!\d)',s),'obsolete budget '+name)
    if ext=='.json':
        obj=json.loads(s,object_pairs_hook=unique)
        counts['json']+=1
        if name.startswith(('ui/package','packaging/scoop/')):
            require(obj['version']==version,p)
            if 'packages' in obj: require(obj['packages']['']['version']==version,p)
    if ext in ('.yaml','.yml'):
        obj=yaml.safe_load(s)
        require(isinstance(obj,dict),p)
        counts['yaml']+=1
        if name.startswith('packaging/winget/'): require(obj['PackageVersion']==version,p)
    if ext=='.iss':
        counts['iss']+=1
        require(re.findall(r'#define AppVersion "([^"]+)"',s)==[version],p)
        require(all(k in s for k in ('[Setup]','[Files]','[Code]','AppVersion={#AppVersion}')),p)
        for mask in re.findall(r'Source: "{#RepoRoot}\\([^"]+)"',s):
            require(any(Path('.').glob(mask)),mask)
    if name.startswith('packaging/'):
        require(all(v==version for v in re.findall(r'releases/download/v(\d+\.\d+\.\d+)',s)),p)
    if name.startswith('README') or name=='docs/index.html':
        require(version in s and set(re.findall(r'CleanupStudio-([\d.]+)-Setup',s))=={version},p)
        require(all(v==version for v in re.findall(r'(?:releases/download/v|softwareVersion": ")(\d+\.\d+\.\d+)',s)),p)
    if ext in ('.md','.html'):
        links=re.findall(r'''(?:href|src)=["']([^"']+)["']''',s)
        if ext=='.md': links+=re.findall(r'\]\(([^)\s]+)\)',s)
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
require('$limit=1500000' in read('tests/Lite.ps1'),'Lite budget')
print(version,counts)
'@ | python -B -
    if($LASTEXITCODE){throw 'Metadata checks failed'}
    git diff --check
    if($LASTEXITCODE){throw 'Working tree whitespace'}
    git diff --cached --check
    if($LASTEXITCODE){throw 'Index whitespace'}
    Write-Host "PASS ($($files.Count) PowerShell ASTs)"
} finally {Pop-Location}
