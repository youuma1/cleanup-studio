"""Opt-in disk benchmark. Run with python tests/disk_stress.py from the repository root.
Compile an isolated copy with synthetic entries and phase clocks. Never walk a real drive.
Pass --baseline to measure the pre-overhaul DiskAnalyzer from Git with the same workload.
"""
from pathlib import Path
import argparse
import subprocess
from xml.sax.saxutils import escape

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--baseline', action='store_true')
args=parser.parse_args()
out=Path('artifacts/local/v2-overhaul')/('stress-base' if args.baseline else 'stress-current')
out.mkdir(parents=True,exist_ok=True)
core=Path('src/Core').resolve()
(out/'Stress.csproj').write_text(f"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><EnableNETAnalyzers>false</EnableNETAnalyzers></PropertyGroup><ItemGroup><Compile Include="{escape(str(core))}/*.cs" Exclude="{escape(str(core))}/DiskAnalyzer.cs" /></ItemGroup></Project>""")
if args.baseline:
    s=subprocess.check_output(['git','show','b5a03c3:src/Core/DiskAnalyzer.cs'],encoding='utf8')
else:
    s=(core/'DiskAnalyzer.cs').read_text(encoding='utf8')
s=s.replace('FastScanner.Walk(rootKey,stats,token,false,false,DateTime.MinValue,true,includeCloud:true)','Load.Rows(rootKey,stats)')
if s.count('Load.Rows(rootKey,stats)')!=1:
    raise RuntimeError('Scanner changed, aborting benchmark')
for key,phase in [('AggregateTree(rootNode,token);','walk'),('var topFiles=topHeap','aggregate'),('result.RefreshCategoryBreakdown();','index'),('result.RebuildGrowthNodes(','snapshot'),('result.Elapsed=elapsed.Elapsed;','growth')]:
 if s.count(key)!=1: raise RuntimeError(key)
 s=s.replace(key,'Load.Mark("'+phase+'");'+key)
(out/'DiskAnalyzer.cs').write_text(s,encoding='utf8')
(out/'Load.cs').write_text(r"""using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace CleanupStudio;
static class Load {
    static Stopwatch clock=new();
    static long allocated;
    public static void Mark(string phase){
        long next=GC.GetAllocatedBytesForCurrentThread();
        Console.Write($"{phase}={clock.Elapsed.TotalMilliseconds:F1}ms/{(next-allocated)/1048576d:F1}MiB ");
        allocated=next;
        clock.Restart();
    }
    public static IEnumerable<ScanEntry> Rows(string root,ScanTotals stats){
        for(int i=0;i<454000;i++){
            string name="model-"+i;
            var path=Path.Join(root,"bucket"+(i/1000),name);
            stats.Directories++;
            yield return new ScanEntry{Path=path,Name=name,Directory=true};
            for(int j=0;j<(i<288000?4:3);j++){
                var file="shard"+j+".gguf";
                long bytes=(i%32==0?4194304:262144)+j;
                stats.Files++;stats.Bytes+=bytes;
                yield return new ScanEntry{Path=Path.Join(path,file),Name=file,Length=bytes,LogicalBytes=bytes};
            }
        }
    }
    static void Main(){
        string dir=Path.GetFullPath("snap-"+Guid.NewGuid().ToString("N"));
        for(int pass=0;pass<4;pass++){
            GC.Collect();
            allocated=GC.GetAllocatedBytesForCurrentThread();
            clock.Restart();
            var scan=DiskAnalyzer.Analyze(@"C:\Synthetic",default,null,null,dir,10485760,100,200,24);
            var json=JsonSerializer.SerializeToUtf8Bytes(new {rows=scan.Root.Children.Take(50).Select(x=>new{x.Name,x.TotalBytes}),largest=scan.TopFiles.Select(x=>new{x.Name,x.FullPath,x.SizeBytes})});
            Mark("slice");
            Console.WriteLine($"files={scan.Root.FileCount} dirs={scan.Root.DirectoryCount} bytes={scan.Root.TotalBytes} previous={scan.HasPreviousSnapshot} json={json.Length}");
            if(scan.Root.FileCount!=1650000||scan.Root.TotalBytes!=635297724240L||pass>0&&!scan.HasPreviousSnapshot)throw new Exception();
        }
    }
}
""")
subprocess.run(['dotnet','run','-c','Release','--project','Stress.csproj'],cwd=out,check=True)
