using System;
using System.Linq;

namespace CleanupStudio;
internal sealed partial class TweakHistoryStore {
    internal sealed record Inspection(string Id,bool On=false,bool Saved=false,bool Conflict=false,string Reason=null,
        bool MatchesBefore=false,bool MatchesAfter=false,bool MatchesDesired=false,bool BuildChanged=false,
        string Stage=null,string UserPolicy=null,string MachinePolicy=null){
        internal bool Drift=>Saved&&Stage!=null&&!MatchesDesired;
    }
    string Policy(RegistryTarget target,bool machine){
        try{
            var s=RegistryIO.Read(target,machine);
            if(s.NativeType==null)return s.KeyExists?"missingValue":"missingKey";
            if(s.NativeType!=4)return "invalid";
            return s.RawBase64 switch {"AQAAAA=="=>"1","AAAAAA=="=>"0",_=>"invalid"};
        }catch(UnauthorizedAccessException){return "denied";}
        catch{return "unavailable";}
    }
    internal Inspection[] Inspect(WindowsBuild os){
        var log=Operations();
        var legacy=Dates();
        return TweakCatalog.All.Select(d=>{
            var id=d.Id;
            if(d.Scope==TweakScope.ReadOnlyDiagnostic)
                return new Inspection(id,Reason:d.HintKey,UserPolicy:Policy(d.Targets[0],false),MachinePolicy:Policy(d.Targets[0],true));
            var saved=log.TryGetValue(id,out var op)||legacy.ContainsKey(id);
            try{
                var now=Capture(d);
                var reason=!d.Compatible(os.Build)?"Unsupported build":legacy.ContainsKey(LegacyId(id))?"Legacy history":
                    d.Targets.Any(Managed)?"Managed policy":null;
                if(op==null){
                    bool on=d.Targets.Select((t,i)=>Snapshot.Target(t,now[i])).SequenceEqual(now);
                    return new Inspection(id,on,saved,saved&&Status(Catalog.Single(t=>t.Id==id)).Conflict,reason);
                }
                var e=op.Entries;
                bool desired=now.SequenceEqual(e.Select(x=>x.DesiredState));
                bool conflict=now.Where((s,i)=>!Original(s,e[i])&&s!=e[i].After).Any();
                return new Inspection(id,desired,true,conflict,reason,now.SequenceEqual(e.Select(x=>x.Before)),
                    now.SequenceEqual(e.Select(x=>x.After??x.Before)),desired,os!=op.OsBuild,op.Stage);
            }catch(UnauthorizedAccessException){return new Inspection(id,false,saved,saved,"Access denied");}
            catch{return new Inspection(id,false,saved,saved,"Unavailable");}
        }).ToArray();
    }
}
